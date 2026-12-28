mod frame;
mod truss;
mod fef;
mod transform;
pub mod cable;
pub mod curved_beam;
pub mod plate;
pub mod fiber_beam;
pub mod quad;
pub mod quad9;
pub mod solid_shell;
pub mod curved_shell;
pub mod connector;

pub use frame::*;
pub use truss::*;
pub use fef::*;
pub use transform::*;
pub use cable::*;
pub use curved_beam::*;
pub use plate::*;
pub use connector::*;

/// The drilling stiffness γ of the quadrilateral shells (MITC4, MITC9 and the curved shell) as a
/// share of G·t. It ties the rotation about the normal to the membrane's own rotation (Hughes &
/// Brezzi 1989, who take γ = G). On a curved surface one element's drilling is part of its
/// neighbour's twist, so a weak tie lets a twisted strip give: at the 1/1000 used until now a strip
/// of 3 m radius was 7 % too flexible (22 % with MITC9) and one of 1 m radius 40 % (100 %), the more
/// so the finer the mesh. At 1/10 they close in on solid elements. The triangular plate keeps
/// 1/1000: its rotation is constant, it does not show the softening, and more would lock it.
pub(crate) const DRILLING_SHARE: f64 = 0.1;

/// The share that ties the two rotations at every point of a four-node shell; `DRILLING_SHARE` ties
/// their means over the element. A bilinear membrane cannot follow the rotation of a wall that bends
/// in its own plane from point to point, only on the mean, and 1/10 at every point made a wall one
/// element deep 20 % too stiff. The small share is what holds the pattern with no mean, + − + −.
/// The biquadratic MITC9 follows it, and takes `DRILLING_SHARE` at every point.
pub(crate) const POINTWISE_DRILLING_SHARE: f64 = 1e-3;

/// `stiffness`·row·rowᵀ added to the element matrix `k`: upper triangle, mirrored, so that the
/// matrix stays exactly symmetric and not only to round-off.
pub(crate) fn add_rank_one<const N: usize>(k: &mut [f64], stiffness: f64, row: &[f64; N]) {
    for r in 0..N {
        if row[r] == 0.0 { continue; }
        for c in r..N {
            let v = stiffness * row[r] * row[c];
            k[r * N + c] += v;
            if c != r { k[c * N + r] += v; }
        }
    }
}

/// The drilling stiffness of a four-node shell, γ·∫(θn − ωn)² dA with γ = `gt`·share: the rows
/// θn − ωn at the integration points with their areas, taken pointwise and on the mean.
pub(crate) fn add_drilling_4(k: &mut [f64], gt: f64, points: &[([f64; 24], f64)]) {
    let (mut sum, mut area) = ([0.0; 24], 0.0);
    for (row, da) in points {
        add_rank_one(k, da * (gt * POINTWISE_DRILLING_SHARE), row);
        for (s, r) in sum.iter_mut().zip(row) { *s += da * r; }
        area += da;
    }
    if area > 0.0 { add_rank_one(k, gt * DRILLING_SHARE / area, &sum); }
}

/// One stress sample of a shell-type element, for discretization-error estimation
/// (`postprocess::discretization`): the plane stress at an integration point of the element's
/// own stress field, in the shell's local frame there.
#[derive(Debug, Clone, Copy)]
pub struct ShellStressSample {
    /// Natural coordinates of the point (ζ through the thickness, −1 bottom … +1 top).
    pub xi: f64,
    pub eta: f64,
    pub zeta: f64,
    /// Global position of the point.
    pub pos: [f64; 3],
    /// Rows: the in-plane axes e1, e2 and the normal e3, in global components.
    pub frame: [[f64; 3]; 3],
    /// Plane stress (σ11, σ22, σ12) in that frame.
    pub sigma: [f64; 3],
    /// Integration weight: the volume the point stands for.
    pub weight: f64,
}
