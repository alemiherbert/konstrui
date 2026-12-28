//! Rotations of a joint that nothing in the model holds, about any axis.
//!
//! A joint of two braces pinned in bending turns freely about the axis square to both of them, and
//! carries every load it is given all the same. K is a sum of positive semi-definite contributions,
//! so a unit vector n with n·K·n = 0 has K·n = 0: the turn is decoupled from the rest of the model,
//! and holding it changes no other answer. About a global axis the assembler has always seen that as
//! a zero diagonal and held it (`assembly::orphan_rotation_dofs_3d`). About any other axis every
//! diagonal is positive, the stiffness stayed singular, and each analysis but the linear one
//! (`stability` finds these turns for it) refused the frame or gave up on it: whether braces that
//! meet at a foot could be solved depended on the way they faced.
//!
//! The turns are read off the matrix, one joint at a time: the null directions of the joint's own
//! rotation block, each then multiplied into the whole matrix to prove that it is null there too.
//! A turn that several joints share, as a column free to spin between its two ends, is not one of
//! them: it leaves a rotation of the member itself undetermined and is still refused.

use super::assembly::constraint_nodes;
use super::dof::DofNumbering;
use super::load_work::add_up;
use super::stability::{sym_eigen_small, LOCAL_FREE};
use crate::linalg::sparse::CscMatrix;
use crate::types::{SolverInput3D, SolverLoad3D};
use std::collections::BTreeMap;

pub(super) type FreeTurn = super::stability::IsolatedReleasedRotation;

const ROUNDING: f64 = 64.0 * f64::EPSILON;

/// Share of the moments at a joint that may act about its free axis as round-off.
const LOAD_ROUND_OFF: f64 = 1e-9;

/// Nodal moments by DOF. They alone can turn a free joint: a member, shell or connector does no
/// work on a turn it does not resist, so neither do the end forces of its own loads.
pub(super) fn nodal_moments<'a>(dof: &DofNumbering, loads: impl IntoIterator<Item = &'a SolverLoad3D>) -> BTreeMap<usize, f64> {
    let mut moments = BTreeMap::new();
    for load in loads {
        let SolverLoad3D::Nodal(load) = load else { continue };
        for (local, value) in (3..6).zip([load.mx, load.my, load.mz]) {
            if value == 0.0 { continue; }
            if let Some(d) = dof.global_dof(load.node_id, local) { *moments.entry(d).or_insert(0.0) += value; }
        }
    }
    moments
}

impl FreeTurn {
    /// Whether these nodal moments turn the joint: nothing would resist them.
    pub(super) fn is_loaded(&self, moments: &BTreeMap<usize, f64>) -> bool {
        let (work, size) = self.axis.iter().fold((0.0f64, 0.0f64), |(work, size), &(d, n, _)| {
            let part = n * moments.get(&d).copied().unwrap_or(0.0);
            (work + part, size + part.abs())
        });
        !work.is_finite() || work.abs() > LOAD_ROUND_OFF * size
    }

    /// Whether the turn moves this DOF, whose own value it leaves undetermined.
    pub(super) fn moves(&self, dof: usize) -> bool {
        self.axis.iter().any(|&(d, n, rounding)| d == dof && n.abs() > rounding)
    }

    /// The stiffness that holds the turn: `stiffness`·n·nᵀ, lower triangle.
    pub(super) fn pins(&self, stiffness: f64) -> impl Iterator<Item = (usize, usize, f64)> + '_ {
        self.axis.iter().flat_map(move |&(i, a, _)| {
            self.axis.iter().filter(move |&&(j, _, _)| i >= j).map(move |&(j, b, _)| (i, j, stiffness * a * b))
        })
    }
}

/// The free rotation DOFs of every node, those of `held` and of `skip`ped nodes left out.
pub(super) fn rotation_groups(
    dof: &DofNumbering, held: &[usize], skip: impl Fn(usize) -> bool,
) -> Vec<(usize, Vec<usize>)> {
    if dof.dofs_per_node < 6 { return Vec::new(); }
    let held: std::collections::HashSet<usize> = held.iter().copied().collect();
    dof.node_order.iter().filter(|&&node| !skip(node)).map(|&node| {
        let free = (3..6).filter_map(|local| dof.global_dof(node, local))
            .filter(|&d| d < dof.n_free && !held.contains(&d)).collect();
        (node, free)
    }).collect()
}

/// Null directions of each group's own block of the matrix `entry` reads.
pub(super) fn candidates(groups: &[(usize, Vec<usize>)], entry: impl Fn(usize, usize) -> f64) -> Vec<FreeTurn> {
    let mut out = Vec::new();
    for (node, dofs) in groups {
        let size = dofs.len();
        if size == 0 { continue; }
        let block: Vec<f64> = dofs.iter().flat_map(|&i| dofs.iter().map(move |&j| (i, j))).map(|(i, j)| entry(i, j)).collect();
        if block.iter().any(|x| !x.is_finite()) { continue; }
        let (values, vectors) = sym_eigen_small(&block, size);
        let top = values.iter().fold(0.0f64, |m, v| m.max(v.abs()));
        let is_free = |v: f64| v.abs() <= LOCAL_FREE * top;
        let gap = values.iter().filter(|&&v| !is_free(v)).fold(f64::INFINITY, |m, v| m.min(v.abs()));
        let rounding = if top > 0.0 { ROUNDING * top / gap } else { 0.0 };
        for c in (0..size).filter(|&c| is_free(values[c])) {
            let axis = dofs.iter().enumerate().map(|(r, &d)| (d, vectors[r * size + c], rounding)).collect();
            out.push(FreeTurn { node: *node, axis });
        }
    }
    out
}

/// The candidates that the whole matrix gives no stiffness and couples to nothing, to round-off.
pub(super) fn proven(k: &CscMatrix, candidates: Vec<FreeTurn>) -> Vec<FreeTurn> {
    if candidates.is_empty() { return candidates; }
    let mut turns_of: Vec<Vec<(usize, f64, f64)>> = vec![Vec::new(); k.n];
    for (t, turn) in candidates.iter().enumerate() {
        for &(d, value, rounding) in &turn.axis { turns_of[d].push((t, value, rounding)); }
    }
    let mut forces: Vec<BTreeMap<usize, (f64, f64)>> = vec![Default::default(); candidates.len()];
    for col in 0..k.n {
        for p in k.col_ptr[col]..k.col_ptr[col + 1] {
            let (row, value) = (k.row_idx[p], k.values[p]);
            let mut add = |from: usize, to: usize| for &(t, n, rounding) in &turns_of[from] {
                let (force, bound) = forces[t].entry(to).or_default();
                *force += value * n;
                *bound = add_up(*bound, value.abs() * (3.0 * ROUNDING * n.abs() + rounding));
            };
            add(col, row);
            if row != col { add(row, col); }
        }
    }
    candidates.into_iter().zip(forces)
        .filter(|(_, rows)| rows.values().all(|&(force, bound)| force.abs() <= bound))
        .map(|(turn, _)| turn).collect()
}

/// The free turns of an assembled 3D stiffness: `held` are the DOFs the assembler already gives
/// artificial stiffness. Nodes a constraint names are left out for the reason the orphan guard
/// leaves them out: their rotation may be tied to another node's.
pub(super) fn of_assembly_3d(
    input: &SolverInput3D, dof: &DofNumbering, held: &[usize],
    entry: impl Fn(usize, usize) -> f64, free_block: impl FnOnce() -> CscMatrix,
) -> Vec<FreeTurn> {
    let tied = constraint_nodes(&input.constraints);
    let found = candidates(&rotation_groups(dof, held, |node| tied.contains(&node)), entry);
    if found.is_empty() { found } else { proven(&free_block(), found) }
}

/// `known`, whose axes the members' own releases give, and the `found` turns of the other joints.
pub(super) fn beside(mut known: Vec<FreeTurn>, found: Vec<FreeTurn>) -> Vec<FreeTurn> {
    let nodes: std::collections::BTreeSet<usize> = known.iter().map(|turn| turn.node).collect();
    known.extend(found.into_iter().filter(|turn| !nodes.contains(&turn.node)));
    known
}

/// Entry (i, j) of a symmetric matrix stored as its lower triangle.
pub(super) fn entry_of(k: &CscMatrix) -> impl Fn(usize, usize) -> f64 + '_ {
    move |i, j| {
        let (row, col) = (i.max(j), i.min(j));
        let span = k.col_ptr[col]..k.col_ptr[col + 1];
        k.row_idx[span.clone()].binary_search(&row).map_or(0.0, |offset| k.values[span.start + offset])
    }
}
