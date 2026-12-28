// Member loads on truss bars reach their nodes by the lever rule.
//
// A truss carries nothing transverse, and until now distributed and point
// loads on one were dropped silently. The simply-supported reactions of the
// bar are statically exact, so a truss under a member load must answer what
// the same bar answers as a frame with both ends hinged — the pinned-pinned
// beam's textbook reactions.
use crate::common::*;
use dedaliano_engine::solver::linear;
use dedaliano_engine::types::*;

const E: f64 = 200000.0;
const A: f64 = 0.01;
const IZ: f64 = 1e-4;

fn bar(elem_type: &str, hinges: (bool, bool), loads: Vec<SolverLoad>) -> SolverInput {
    make_input(
        vec![(1, 0.0, 0.0), (2, 4.0, 0.0)],
        vec![(1, E, 0.3)],
        vec![(1, A, IZ)],
        vec![(1, elem_type, 1, 2, 1, 1, hinges.0, hinges.1)],
        vec![(1, 1, "pinned"), (2, 2, "rollerX")],
        loads,
    )
}

fn verticals(r: &dedaliano_engine::types::AnalysisResults) -> (f64, f64) {
    let ri = r.reactions.iter().find(|x| x.node_id == 1).unwrap().rz;
    let rj = r.reactions.iter().find(|x| x.node_id == 2).unwrap().rz;
    (ri, rj)
}

#[test]
fn uniform_distributed_on_a_truss_matches_the_hinged_beam() {
    let q = -10.0;
    let load = SolverLoad::Distributed(SolverDistributedLoad { element_id: 1, q_i: q, q_j: q, a: None, b: None });
    let (ti, tj) = verticals(&linear::solve_2d(&bar("truss", (false, false), vec![load.clone()])).unwrap());
    let (fi, fj) = verticals(&linear::solve_2d(&bar("frame", (true, true), vec![load])).unwrap());
    assert!((ti - fi).abs() < 1e-9 && (tj - fj).abs() < 1e-9,
        "truss ({ti},{tj}) vs hinged frame ({fi},{fj})");
    assert!((ti - 20.0).abs() < 1e-9 && (tj - 20.0).abs() < 1e-9, "qL/2 each: {ti}, {tj}");
}

#[test]
fn trapezoid_on_a_truss_follows_the_lever_rule() {
    // q from 0 at I to −12 at J over the full bar: W = 24 at x̄ = 8/3 from I.
    let load = SolverLoad::Distributed(SolverDistributedLoad { element_id: 1, q_i: 0.0, q_j: -12.0, a: None, b: None });
    let (ti, tj) = verticals(&linear::solve_2d(&bar("truss", (false, false), vec![load.clone()])).unwrap());
    let (fi, fj) = verticals(&linear::solve_2d(&bar("frame", (true, true), vec![load])).unwrap());
    assert!((ti - fi).abs() < 1e-9 && (tj - fj).abs() < 1e-9);
    assert!((ti - 8.0).abs() < 1e-9 && (tj - 16.0).abs() < 1e-9, "W(L−x̄)/L, W·x̄/L: {ti}, {tj}");
}

#[test]
fn an_antisymmetric_load_is_a_pure_couple_on_a_truss() {
    // q = −10 at I growing to +10 at J: W = 0, and the transfer must not divide by it.
    let load = SolverLoad::Distributed(SolverDistributedLoad { element_id: 1, q_i: -10.0, q_j: 10.0, a: None, b: None });
    let r = linear::solve_2d(&bar("truss", (false, false), vec![load.clone()])).unwrap();
    let (fi, fj) = verticals(&linear::solve_2d(&bar("frame", (true, true), vec![load])).unwrap());
    let (ti, tj) = verticals(&r);
    assert!((ti - fi).abs() < 1e-9 && (tj - fj).abs() < 1e-9);
    assert!((ti + tj).abs() < 1e-9, "no net force from an antisymmetric load");
}

#[test]
fn a_point_load_and_a_moment_on_a_truss_reach_the_nodes() {
    let loads = vec![
        SolverLoad::PointOnElement(SolverPointLoadOnElement { element_id: 1, p: -10.0, a: 1.0, px: None, my: None }),
        SolverLoad::PointOnElement(SolverPointLoadOnElement { element_id: 1, p: 0.0, a: 2.0, px: Some(6.0), my: Some(4.0) }),
    ];
    let r = linear::solve_2d(&bar("truss", (false, false), loads.clone())).unwrap();
    let rf = linear::solve_2d(&bar("frame", (true, true), loads)).unwrap();
    let (ti, tj) = verticals(&r);
    let (fi, fj) = verticals(&rf);
    assert!((ti - fi).abs() < 1e-9 && (tj - fj).abs() < 1e-9);
    // Transverse: −10 at a=1 → −7.5 / −2.5; the 4 kN·m couple adds ∓1: −8.5 and −1.5.
    assert!((ti - 8.5).abs() < 1e-9 && (tj - 1.5).abs() < 1e-9, "{ti}, {tj}");
    // Axial: the roller restrains no x, so the whole 6 kN balances at the pin —
    // and it is exactly what the hinged frame reports.
    let rxi = r.reactions.iter().find(|x| x.node_id == 1).unwrap().rx;
    let rxf = rf.reactions.iter().find(|x| x.node_id == 1).unwrap().rx;
    assert!((rxi - rxf).abs() < 1e-9 && (rxi + 6.0).abs() < 1e-9, "axial lever: {rxi} vs frame {rxf}");
}

// ─── 3D ─────────────────────────────────────────────────────────────

fn bar_3d(loads: Vec<SolverLoad3D>) -> SolverInput3D {
    use std::collections::HashMap;
    let nodes = HashMap::from([
        ("1".to_string(), SolverNode3D { id: 1, x: 0.0, y: 0.0, z: 0.0 }),
        ("2".to_string(), SolverNode3D { id: 2, x: 0.0, y: 0.0, z: 4.0 }),
    ]);
    let materials = HashMap::from([("1".to_string(), SolverMaterial { id: 1, e: E, nu: 0.3 })]);
    let sections = HashMap::from([("1".to_string(), SolverSection3D { id: 1, name: None, a: A, iy: IZ, iz: IZ, j: 1e-5, cw: None, as_y: None, as_z: None, shear_center_y: None, shear_center_z: None })]);
    let elements = HashMap::from([("1".to_string(), SolverElement3D {
        id: 1, elem_type: "truss".to_string(), node_i: 1, node_j: 2, material_id: 1, section_id: 1,
        local_yx: None, local_yy: None, local_yz: None, roll_angle: None,
        release_t_start: false, release_t_end: false,
        release_my_start: false, release_my_end: false, release_mz_start: false, release_mz_end: false,
    })]);
    let fixed = SolverSupport3D {
        node_id: 1, rx: true, ry: true, rz: true, rrx: true, rry: true, rrz: true,
        kx: None, ky: None, kz: None, krx: None, kry: None, krz: None,
        dx: None, dy: None, dz: None, drx: None, dry: None, drz: None,
        rw: None, kw: None, normal_x: None, normal_y: None, normal_z: None, is_inclined: None,
    };
    let roller = SolverSupport3D {
        node_id: 2, rx: true, ry: true, rz: false, rrx: true, rry: true, rrz: true,
        kx: None, ky: None, kz: None, krx: None, kry: None, krz: None,
        dx: None, dy: None, dz: None, drx: None, dry: None, drz: None,
        rw: None, kw: None, normal_x: None, normal_y: None, normal_z: None, is_inclined: None,
    };
    let supports = HashMap::from([("1".to_string(), fixed), ("2".to_string(), roller)]);
    SolverInput3D {
        nodes, materials, sections, elements, supports, loads,
        plates: HashMap::new(), quads: HashMap::new(), constraints: vec![], connectors: HashMap::new(),
        curved_shells: HashMap::new(), left_hand: None,
        quad9s: HashMap::new(), solid_shells: HashMap::new(), curved_beams: vec![], solver_options: None, masses: Default::default(),
    }
}

#[test]
fn a_transverse_distributed_load_on_a_3d_truss_reaches_the_nodes() {
    // Bar along global z; qYI = −12 uniform: local y is what the frame computes,
    // the reactions split qL/2 each in that direction and nowhere else.
    let load = SolverLoad3D::Distributed(SolverDistributedLoad3D {
        element_id: 1, q_xi: 0.0, q_xj: 0.0, q_yi: -12.0, q_yj: -12.0, q_zi: 0.0, q_zj: 0.0, a: None, b: None,
    });
    let r = linear::solve_3d(&bar_3d(vec![load])).unwrap();
    let ri = r.reactions.iter().find(|x| x.node_id == 1).unwrap();
    let rj = r.reactions.iter().find(|x| x.node_id == 2).unwrap();
    let mag_i = (ri.fx * ri.fx + ri.fy * ri.fy + ri.fz * ri.fz).sqrt();
    let mag_j = (rj.fx * rj.fx + rj.fy * rj.fy + rj.fz * rj.fz).sqrt();
    assert!((mag_i - 24.0).abs() < 1e-9, "|R_I| = qL/2 = 24: {mag_i} ({ri:?})");
    assert!((mag_j - 24.0).abs() < 1e-9, "|R_J| = qL/2 = 24: {mag_j}");
    // Both reactions point the same way, opposite the load, along one transverse axis.
    assert!((ri.fx * rj.fx + ri.fy * rj.fy + ri.fz * rj.fz) > 0.0);
}

#[test]
fn a_point_load_on_a_3d_truss_reaches_the_nodes() {
    let load = SolverLoad3D::PointOnElement(SolverPointLoad3D { px: 0.0, element_id: 1, a: 1.0, py: -8.0, pz: 0.0 });
    let r = linear::solve_3d(&bar_3d(vec![load])).unwrap();
    let ri = r.reactions.iter().find(|x| x.node_id == 1).unwrap();
    let rj = r.reactions.iter().find(|x| x.node_id == 2).unwrap();
    let mag_i = (ri.fx * ri.fx + ri.fy * ri.fy + ri.fz * ri.fz).sqrt();
    let mag_j = (rj.fx * rj.fx + rj.fy * rj.fy + rj.fz * rj.fz).sqrt();
    assert!((mag_i - 6.0).abs() < 1e-9, "P(1−a/L) = 6: {mag_i}");
    assert!((mag_j - 2.0).abs() < 1e-9, "P·a/L = 2: {mag_j}");
}

#[test]
fn the_sparse_2d_assembly_carries_the_same_truss_member_loads() {
    // The sparse assembly kept a truss branch of its own, thermal only; the 2D time
    // history reads its load vector.
    use dedaliano_engine::solver::assembly::{assemble_2d, assemble_sparse_2d};
    use dedaliano_engine::solver::dof::DofNumbering;
    let input = bar("truss", (false, false), vec![
        SolverLoad::PointOnElement(SolverPointLoadOnElement { element_id: 1, a: 1.0, p: -10.0, px: Some(4.0), my: Some(2.0) }),
        SolverLoad::Distributed(SolverDistributedLoad { element_id: 1, q_i: -3.0, q_j: -1.0, a: Some(0.5), b: Some(3.0) }),
    ]);
    let dof = DofNumbering::build_2d(&input);
    let dense = assemble_2d(&input, &dof).f;
    let sparse = assemble_sparse_2d(&input, &dof).f;
    assert!(dense.iter().any(|v| v.abs() > 1.0), "the loads reach the nodes: {dense:?}");
    for (a, b) in dense.iter().zip(&sparse) {
        assert!((a - b).abs() < 1e-12, "dense {dense:?} vs sparse {sparse:?}");
    }
}

#[cfg(feature = "parallel")]
#[test]
fn the_parallel_3d_load_vector_carries_the_same_truss_member_loads() {
    // The parallel 3D assembler's truss branch used to keep only axial and
    // thermal; the transverse lever rule and point loads come from the same
    // helper the dense path uses.
    use dedaliano_engine::solver::assembly::assemble_load_vector_3d_dense;
    use dedaliano_engine::solver::dof::DofNumbering;
    use dedaliano_engine::solver::sparse_assembly::assemble_load_vector_3d_sparse_parallel;
    let input = bar_3d(vec![
        SolverLoad3D::Distributed(SolverDistributedLoad3D {
            element_id: 1, q_xi: 1.0, q_xj: 3.0, q_yi: -12.0, q_yj: -4.0, q_zi: 2.0, q_zj: 2.0,
            a: Some(0.5), b: Some(3.0),
        }),
        SolverLoad3D::PointOnElement(SolverPointLoad3D { px: 0.0, element_id: 1, a: 1.0, py: -8.0, pz: 5.0 }),
        SolverLoad3D::Thermal(SolverThermalLoad3D { element_id: 1, dt_uniform: 15.0, dt_gradient_y: 0.0, dt_gradient_z: 0.0, alpha: None, depth_y: None, depth_z: None }),
    ]);
    let dof = DofNumbering::build_3d(&input);
    let dense = assemble_load_vector_3d_dense(&input, &input.loads, &dof, &[]);
    let parallel = assemble_load_vector_3d_sparse_parallel(&input, &input.loads, &dof, &[]);
    assert!(dense.iter().any(|v| v.abs() > 1.0), "the loads reach the nodes: {dense:?}");
    assert_eq!(dense.len(), parallel.len());
    for (a, b) in dense.iter().zip(&parallel) {
        assert!((a - b).abs() < 1e-12, "dense {dense:?} vs parallel {parallel:?}");
    }
}

// ─── The bar's own shear and bending ─────────────────────────────────
//
// The joints received the load, but the bar itself reported zero shear and its diagrams left the
// load out, with no warning: a 4 m bar under 10 kN/m showed 0 kN and 0 kN·m in place of 20 and 20.
// A truss bar must report what the member hinged at both ends reports.

/// Every number of two results, compared under the same key; a truss carries no hinge or release
/// flags, so those are skipped.
fn assert_same_numbers(a: &serde_json::Value, b: &serde_json::Value, tol: f64, at: &str) {
    use serde_json::Value;
    match (a, b) {
        (Value::Object(x), Value::Object(y)) => {
            for (k, v) in x {
                if k.starts_with("hinge") || k.starts_with("release") { continue; }
                assert_same_numbers(v, y.get(k).unwrap_or(&Value::Null), tol, &format!("{at}.{k}"));
            }
        }
        (Value::Array(x), Value::Array(y)) => {
            assert_eq!(x.len(), y.len(), "{at}: {a} vs {b}");
            for (i, (v, w)) in x.iter().zip(y).enumerate() { assert_same_numbers(v, w, tol, &format!("{at}[{i}]")); }
        }
        (Value::Number(x), Value::Number(y)) => {
            let (x, y) = (x.as_f64().unwrap(), y.as_f64().unwrap());
            assert!((x - y).abs() <= tol * (1.0 + y.abs()), "{at}: truss {x} vs hinged member {y}");
        }
        _ => assert_eq!(a, b, "{at}"),
    }
}

/// A portal with a loaded bar from one foot to the opposite corner.
fn braced_portal_2d(kind: &str, push: f64) -> SolverInput {
    let hinged = kind == "frame";
    make_input(
        vec![(1, 0.0, 0.0), (2, 0.0, 4.0), (3, 5.0, 4.0), (4, 5.0, 0.0)],
        vec![(1, E, 0.3)],
        vec![(1, A, IZ), (2, 2e-3, 2e-6)],
        vec![
            (1, "frame", 1, 2, 1, 1, false, false), (2, "frame", 2, 3, 1, 1, false, false),
            (3, "frame", 4, 3, 1, 1, false, false), (4, kind, 1, 3, 1, 2, hinged, hinged),
        ],
        vec![(1, 1, "fixed"), (2, 4, "fixed")],
        vec![
            SolverLoad::Nodal(SolverNodalLoad { node_id: 3, fx: -push, fz: -push, my: 0.0 }),
            SolverLoad::Distributed(SolverDistributedLoad { element_id: 4, q_i: -6.0, q_j: -6.0, a: None, b: None }),
            SolverLoad::Distributed(SolverDistributedLoad { element_id: 4, q_i: 0.0, q_j: 9.0, a: Some(1.0), b: Some(3.5) }),
            SolverLoad::PointOnElement(SolverPointLoadOnElement { element_id: 4, a: 2.2, p: -7.0, px: Some(3.0), my: Some(2.5) }),
        ],
    )
}

fn braced_portal_3d(kind: &str, push: f64) -> SolverInput3D {
    let fixed = vec![true; 6];
    let mut input = make_3d_input(
        vec![(1, 0.0, 0.0, 0.0), (2, 0.0, 0.0, 4.0), (3, 5.0, 1.0, 4.0), (4, 5.0, 1.0, 0.0)],
        vec![(1, E, 0.3)],
        vec![(1, A, IZ, 2.0 * IZ, 1e-4), (2, 2e-3, 2e-6, 3e-6, 1e-6)],
        vec![(1, "frame", 1, 2, 1, 1), (2, "frame", 2, 3, 1, 1), (3, "frame", 4, 3, 1, 1), (4, kind, 1, 3, 1, 2)],
        vec![(1, fixed.clone()), (4, fixed)],
        vec![
            SolverLoad3D::Nodal(SolverNodalLoad3D { node_id: 3, fx: -push, fy: 0.4 * push, fz: -push, mx: 0.0, my: 0.0, mz: 0.0, bw: None }),
            SolverLoad3D::Distributed(SolverDistributedLoad3D { element_id: 4, q_xi: 0.0, q_xj: 0.0, q_yi: 2.0, q_yj: 2.0, q_zi: -6.0, q_zj: -6.0, a: None, b: None }),
            SolverLoad3D::Distributed(SolverDistributedLoad3D { element_id: 4, q_xi: 1.0, q_xj: 2.0, q_yi: 0.0, q_yj: 5.0, q_zi: 3.0, q_zj: 0.0, a: Some(1.0), b: Some(3.5) }),
            SolverLoad3D::PointOnElement(SolverPointLoad3D { element_id: 4, a: 2.2, px: 3.0, py: -4.0, pz: -7.0 }),
        ],
    );
    let bar = input.elements.get_mut("4").unwrap();
    bar.roll_angle = Some(35.0);
    if kind == "frame" {
        bar.release_my_start = true;
        bar.release_my_end = true;
        bar.release_mz_start = true;
        bar.release_mz_end = true;
        bar.release_t_end = true;
    }
    input
}

#[test]
fn a_loaded_bar_reports_its_shear_and_bending() {
    use dedaliano_engine::postprocess::diagrams::{compute_diagram_value_at, try_compute_diagrams_2d};
    let load = SolverLoad::Distributed(SolverDistributedLoad { element_id: 1, q_i: -10.0, q_j: -10.0, a: None, b: None });
    let input = bar("truss", (false, false), vec![load]);
    let r = linear::solve_2d(&input).unwrap();
    let f = &r.element_forces[0];
    assert!((f.v_start - 20.0).abs() < 1e-12 && (f.v_end + 20.0).abs() < 1e-12, "qL/2: {}, {}", f.v_start, f.v_end);
    assert!((compute_diagram_value_at("moment", 0.5, f).abs() - 20.0).abs() < 1e-12, "qL²/8 at midspan");
    assert_eq!((f.m_start, f.m_end), (0.0, 0.0), "no moment at a pin");
    let hinged = SolverInput { elements: bar("frame", (true, true), vec![]).elements, ..input.clone() };
    let rh = linear::solve_2d(&hinged).unwrap();
    assert_same_numbers(
        &serde_json::to_value(try_compute_diagrams_2d(&input, &r).unwrap()).unwrap(),
        &serde_json::to_value(try_compute_diagrams_2d(&hinged, &rh).unwrap()).unwrap(), 1e-12, "diagrams",
    );
}

#[test]
fn a_loaded_bar_reports_what_the_hinged_member_does_in_2d() {
    use dedaliano_engine::solver::{corotational::solve_corotational_2d, pdelta::solve_pdelta_2d};
    let forces = |r: AnalysisResults| serde_json::to_value(r.element_forces).unwrap();
    let (t, h) = (braced_portal_2d("truss", 40.0), braced_portal_2d("frame", 40.0));
    assert_same_numbers(&forces(linear::solve_2d(&t).unwrap()), &forces(linear::solve_2d(&h).unwrap()), 1e-9, "linear");
    assert_same_numbers(
        &forces(solve_pdelta_2d(&t, 50, 1e-10).unwrap().results),
        // Its shears are square to the bar as drawn, so the hinged member's hold N·Δ/L as well.
        &forces(solve_pdelta_2d(&h, 50, 1e-10).unwrap().results), 1e-3, "P-Delta",
    );
    // A push that turns the bar by several degrees: the loads keep their direction, so part of
    // them comes to act along the bar.
    let (t, h) = (braced_portal_2d("truss", 900.0), braced_portal_2d("frame", 900.0));
    let (rt, rh) = (solve_corotational_2d(&t, 60, 1e-9, 10, false).unwrap(), solve_corotational_2d(&h, 60, 1e-9, 10, false).unwrap());
    assert!(rt.converged && rh.converged);
    assert_same_numbers(&forces(rt.results), &forces(rh.results), 1e-6, "large displacement");
}

#[test]
fn a_loaded_bar_reports_what_the_released_member_does_in_3d() {
    use dedaliano_engine::postprocess::diagrams_3d::try_compute_diagrams_3d;
    use dedaliano_engine::solver::{corotational::solve_corotational_3d, pdelta::solve_pdelta_3d};
    let forces = |r: &AnalysisResults3D| serde_json::to_value(&r.element_forces).unwrap();
    let (t, h) = (braced_portal_3d("truss", 40.0), braced_portal_3d("frame", 40.0));
    let (rt, rh) = (linear::solve_3d(&t).unwrap(), linear::solve_3d(&h).unwrap());
    let f = rt.element_forces.iter().find(|f| f.element_id == 4).unwrap();
    assert!(f.vz_start.abs() > 5.0 && f.vy_start.abs() > 1.0, "the bar's shears: {f:?}");
    assert_same_numbers(&forces(&rt), &forces(&rh), 1e-9, "linear");
    let shears = |r: &AnalysisResults3D| {
        let f = r.element_forces.iter().find(|f| f.element_id == 4).unwrap();
        [f.vy_start, f.vz_start, f.vy_end, f.vz_end]
    };
    let diagrams = |r: &AnalysisResults3D| try_compute_diagrams_3d(r).unwrap();
    let moment = |d: &dedaliano_engine::postprocess::diagrams_3d::DiagramResults3D| d.moment_y.iter().find(|m| m.element_id == 4).unwrap().max_abs_value;
    assert!((moment(&diagrams(&rt)) - moment(&diagrams(&rh))).abs() < 1e-9 && moment(&diagrams(&rt)) > 5.0);
    // The axial force of a displaced bar has a part square to the bar as drawn, N·Δ/L. The released
    // member counts it with its shear; a bar's shear is that of its own loads, as in the linear analysis.
    let pt = solve_pdelta_3d(&t, 50, 1e-10).unwrap().results;
    for (a, b) in shears(&pt).into_iter().zip(shears(&rt)) { assert!((a - b).abs() < 1e-9, "P-Delta shear {a} vs {b}"); }
    let (ct, ch) = (solve_corotational_3d(&t, 60, 1e-9, 5, false).unwrap(), solve_corotational_3d(&h, 60, 1e-9, 5, false).unwrap());
    assert!(ct.converged && ch.converged);
    for (a, b) in shears(&ct.results).into_iter().zip(shears(&ch.results)) { assert!((a - b).abs() < 1e-5 * (1.0 + b.abs()), "large displacement shear {a} vs {b}"); }
}

#[test]
fn a_train_over_a_bar_leaves_the_hinged_members_envelope() {
    use dedaliano_engine::solver::moving_loads::solve_moving_loads_2d;
    let run = |kind: &str| {
        let hinged = kind == "frame";
        let input = MovingLoadInput {
            solver: make_input(
                vec![(1, 0.0, 0.0), (2, 4.0, 0.0), (3, 9.0, 1.0)], vec![(1, E, 0.3)], vec![(1, A, IZ)],
                vec![(1, kind, 1, 2, 1, 1, hinged, hinged), (2, kind, 2, 3, 1, 1, hinged, hinged)],
                vec![(1, 1, "pinned"), (2, 2, "pinned"), (3, 3, "pinned")], vec![],
            ),
            train: LoadTrain { name: "two axles".into(), axles: vec![Axle { offset: 0.0, weight: 60.0 }, Axle { offset: 1.5, weight: 40.0 }] },
            path_element_ids: Some(vec![1, 2]),
            step: Some(0.25),
        };
        serde_json::to_value(solve_moving_loads_2d(&input).unwrap().elements).unwrap()
    };
    let (truss, hinged) = (run("truss"), run("frame"));
    assert!(truss["1"]["vMaxPos"].as_f64().unwrap() > 50.0, "{truss}");
    assert_same_numbers(&truss, &hinged, 1e-9, "envelope");
}
