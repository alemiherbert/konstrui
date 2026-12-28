//! Joints that turn freely.
//!
//! Two braces pinned in bending that meet on a pinned foot leave that foot free to turn about the
//! axis square to both. It carries every load all the same, and nothing else feels the turn. The
//! linear analysis solved such a frame whichever way it faced; the others did only when that axis
//! was a global one, so the same braced bay was solved along X and refused at 35° to it. Found by
//! comparing random 3D frames with OpenSees. Here one bay is analysed as drawn along the global
//! axes and turned out of them, and every answer has to turn with it.

use dedaliano_engine::solver::{
    buckling::solve_buckling_3d, corotational::solve_corotational_3d, harmonic::{solve_harmonic_3d, HarmonicInput3D},
    linear::solve_3d, material_nonlinear::solve_nonlinear_material_3d, modal::solve_modal_3d,
    pdelta::solve_pdelta_3d, time_integration::solve_time_history_3d,
};
use dedaliano_engine::types::*;
use serde_json::{json, Value};

type Mat = [[f64; 3]; 3];

const STRAIGHT: Mat = [[1.0, 0.0, 0.0], [0.0, 1.0, 0.0], [0.0, 0.0, 1.0]];

/// 20° about X, then 35° about Z: no axis of the bay stays a global one.
fn turned() -> Mat {
    let ((sx, cx), (sz, cz)) = (20.0f64.to_radians().sin_cos(), 35.0f64.to_radians().sin_cos());
    [[cz, -sz * cx, sz * sx], [sz, cz * cx, -cz * sx], [0.0, sx, cx]]
}

fn turn(r: &Mat, v: [f64; 3]) -> [f64; 3] {
    std::array::from_fn(|i| (0..3).map(|j| r[i][j] * v[j]).sum())
}

/// A portal of two fixed columns and a beam, with two braces from a pinned foot at mid-span to its
/// corners. `foot_moment` acts on that foot; `connector` puts a point spring between it and the ground.
fn braced_bay(r: &Mat, foot_moment: [f64; 3], connector: bool) -> Value {
    let node = |id: usize, p: [f64; 3]| { let p = turn(r, p); json!({"id": id, "x": p[0], "y": p[1], "z": p[2]}) };
    let normal = turn(r, [0.0, 1.0, 0.0]);
    let member = |id: usize, i: usize, j: usize, section: usize, pinned: bool| json!({
        "id": id, "type": "frame", "nodeI": i, "nodeJ": j, "materialId": 1, "sectionId": section,
        "localYx": normal[0], "localYy": normal[1], "localYz": normal[2],
        "releaseMyStart": pinned, "releaseMyEnd": pinned, "releaseMzStart": pinned, "releaseMzEnd": pinned,
    });
    let load = |id: usize, f: [f64; 3], m: [f64; 3]| {
        let (f, m) = (turn(r, f), turn(r, m));
        json!({"type": "nodal", "data": {"nodeId": id, "fx": f[0], "fy": f[1], "fz": f[2], "mx": m[0], "my": m[1], "mz": m[2]}})
    };
    let fixed = |id: usize| json!({"nodeId": id, "rx": true, "ry": true, "rz": true, "rrx": true, "rry": true, "rrz": true});
    let mut bay = json!({
        "nodes": {"1": node(1, [0.0, 0.0, 0.0]), "2": node(2, [0.0, 0.0, 4.0]), "3": node(3, [2.5, 0.0, 0.0]),
                  "4": node(4, [6.0, 0.0, 4.0]), "5": node(5, [6.0, 0.0, 0.0])},
        "materials": {"1": {"id": 1, "e": 200_000.0, "nu": 0.3}},
        "sections": {"1": {"id": 1, "a": 0.0078, "iy": 5.7e-5, "iz": 2e-5, "j": 6e-7},
                     "2": {"id": 2, "a": 0.0021, "iy": 2.4e-6, "iz": 2.4e-6, "j": 4.8e-6}},
        "elements": {"1": member(1, 1, 2, 1, false), "2": member(2, 5, 4, 1, false), "3": member(3, 2, 4, 1, false),
                     "4": member(4, 3, 2, 2, true), "5": member(5, 3, 4, 2, true)},
        "supports": {"1": fixed(1), "2": fixed(5),
                     "3": {"nodeId": 3, "rx": true, "ry": true, "rz": true, "rrx": false, "rry": false, "rrz": false}},
        "loads": [load(2, [30.0, 4.0, -300.0], [0.0; 3]), load(4, [0.0, -2.0, -200.0], [0.0; 3])],
    });
    if foot_moment != [0.0; 3] { bay["loads"].as_array_mut().unwrap().push(load(3, [0.0; 3], foot_moment)); }
    if connector {
        bay["nodes"]["6"] = node(6, [2.5, 0.0, 0.0]);
        bay["supports"]["3"] = fixed(6);
        bay["connectors"] = json!({"1": {"id": 1, "nodeI": 6, "nodeJ": 3, "kAxial": 1e5, "kShear": 1e5, "kShearZ": 1e5}});
    }
    bay
}

fn model(bay: &Value) -> SolverInput3D { serde_json::from_value(bay.clone()).unwrap() }

fn densities() -> Value { json!({"1": 7850.0}) }

/// Movements of the joints, turned back into the axes the bay is drawn in.
fn moves(r: &Mat, at: &[Displacement3D]) -> Vec<f64> {
    (1..=5).flat_map(|id| {
        let d = at.iter().find(|d| d.node_id == id).unwrap();
        std::array::from_fn::<f64, 3, _>(|j| r[0][j] * d.ux + r[1][j] * d.uy + r[2][j] * d.uz)
    }).collect()
}

type Analysis = (&'static str, fn(&Mat, &Value) -> Result<Vec<f64>, String>);

fn time_history(r: &Mat, bay: &Value, history: Value) -> Result<Vec<f64>, String> {
    let pull = turn(r, [1.0, 0.3, 0.0]);
    let quake = |k: f64| (0..=40).map(|i| k * (0.4 * i as f64).sin()).collect::<Vec<_>>();
    let input: TimeHistoryInput3D = serde_json::from_value(json!({
        "solver": bay, "densities": densities(), "timeStep": 0.005, "nSteps": 40, "dampingXi": 0.05,
        "groundAccelX": quake(pull[0]), "groundAccelY": quake(pull[1]), "groundAccelZ": quake(pull[2]), "forceHistory": history,
    })).unwrap();
    solve_time_history_3d(&input).map(|h| {
        let top = h.node_histories.iter().find(|n| n.node_id == 2).unwrap();
        (0..=40).step_by(10).flat_map(|i| {
            std::array::from_fn::<f64, 3, _>(|j| r[0][j] * top.ux[i] + r[1][j] * top.uy[i] + r[2][j] * top.uz[i])
        }).collect()
    })
}

/// How far joint 2 swings, whatever the axes.
fn harmonic(_: &Mat, bay: &Value) -> Result<Vec<f64>, String> {
    let mut squares = [0.0; 2];
    for axis in ["x", "y", "z"] {
        let input: HarmonicInput3D = serde_json::from_value(json!({
            "solver": bay, "densities": densities(), "frequencies": [3.0, 25.0], "responseNodeId": 2, "responseDof": axis,
        })).unwrap();
        for (sum, point) in squares.iter_mut().zip(solve_harmonic_3d(&input)?.response_points) { *sum += point.amplitude.powi(2); }
    }
    Ok(squares.iter().map(|s| s.sqrt()).collect())
}

const ANALYSES: [Analysis; 8] = [
    ("linear", |r, bay| solve_3d(&model(bay)).map(|a| moves(r, &a.displacements))),
    ("P-Delta", |r, bay| solve_pdelta_3d(&model(bay), 50, 1e-10).map(|a| { assert!(a.converged, "P-Delta"); moves(r, &a.results.displacements) })),
    ("buckling", |_, bay| solve_buckling_3d(&model(bay), 3).map(|a| a.modes.iter().map(|m| m.load_factor).collect())),
    ("vibration", |_, bay| solve_modal_3d(&model(bay), &serde_json::from_value(densities()).unwrap(), 5).map(|a| a.modes.iter().map(|m| m.frequency).collect())),
    ("harmonic response", harmonic),
    ("time history", |r, bay| time_history(r, bay, Value::Null)),
    ("large displacement", |r, bay| solve_corotational_3d(&model(bay), 50, 1e-9, 4, false).map(|a| { assert!(a.converged, "large displacement"); moves(r, &a.results.displacements) })),
    ("yielding", |r, bay| {
        let input = serde_json::from_value(json!({
            "solver": bay, "maxIter": 50, "tolerance": 1e-9, "nIncrements": 4, "materialModels": {}, "sectionCapacities": {},
        })).unwrap();
        solve_nonlinear_material_3d(&input).map(|a| { assert!(a.converged, "yielding"); moves(r, &a.results.displacements) })
    }),
];

fn assert_same(analysis: &str, turned: &[f64], straight: &[f64], tol: f64) {
    assert_eq!(turned.len(), straight.len(), "{analysis}");
    let size = straight.iter().fold(0.0f64, |m, x| m.max(x.abs()));
    assert!(size > 0.0, "{analysis} moved nothing");
    for (a, b) in turned.iter().zip(straight) {
        assert!((a - b).abs() <= tol * size, "{analysis}: {a} turned, {b} along the axes ({turned:?} vs {straight:?})");
    }
}

#[test]
fn a_braced_bay_is_solved_whichever_way_it_faces() {
    // The last moment lies in the plane of the braces, whose twist carries it.
    for foot_moment in [[0.0; 3], [0.3, 0.0, 0.5]] {
        for (name, run) in ANALYSES {
            // As the bay leans, that plane tilts away from the moment, and nothing resists the rest.
            if name == "large displacement" && foot_moment != [0.0; 3] { continue; }
            let straight = run(&STRAIGHT, &braced_bay(&STRAIGHT, foot_moment, false)).unwrap_or_else(|e| panic!("{name}, along the axes: {e}"));
            let r = turned();
            let skew = run(&r, &braced_bay(&r, foot_moment, false)).unwrap_or_else(|e| panic!("{name}, turned: {e}"));
            assert_same(name, &skew, &straight, 1e-7);
        }
    }
}

#[test]
fn a_moment_that_turns_the_free_foot_is_refused_in_every_analysis() {
    let about_the_free_axis = [0.0, 1.5, 0.0];
    for r in [STRAIGHT, turned()] {
        for (name, run) in ANALYSES {
            // Vibration has no loads, and a history of ground motion leaves the steady ones out.
            if matches!(name, "vibration" | "time history") { continue; }
            let error = run(&r, &braced_bay(&r, about_the_free_axis, false)).map(|_| ()).expect_err(name);
            assert!(error.contains("Nodal moment at node 3"), "{name}: {error}");
        }
        let m = turn(&r, about_the_free_axis);
        let history = json!([{"time": 0.0, "loads": [{"nodeId": 3, "fx": 0.0, "fy": 0.0, "fz": 0.0, "mx": m[0], "my": m[1], "mz": m[2]}]}]);
        let error = time_history(&r, &braced_bay(&r, [0.0; 3], false), history).expect_err("force history");
        assert!(error.contains("Nodal moment at node 3"), "force history: {error}");
    }
}

#[test]
fn a_frame_that_can_really_move_is_still_refused() {
    for r in [STRAIGHT, turned()] {
        // Both column feet hinged about the line between them: the bay falls over.
        let mut bay = braced_bay(&r, [0.0; 3], false);
        for column in ["1", "2"] { for hinge in ["releaseMyStart", "releaseMzStart"] { bay["elements"][column][hinge] = json!(true); } }
        for (name, run) in ANALYSES {
            // Shaken, its mass resists; and large displacements may follow it down to where it hangs.
            if matches!(name, "harmonic response" | "time history" | "large displacement") { continue; }
            assert!(run(&r, &bay).is_err(), "{name} answered for a bay that falls over");
        }
    }
}

#[test]
fn a_point_connector_is_not_blamed_for_a_joint_that_turns_freely() {
    let r = turned();
    for (name, run) in ANALYSES {
        let straight = run(&STRAIGHT, &braced_bay(&STRAIGHT, [0.0; 3], true)).unwrap_or_else(|e| panic!("{name}, along the axes: {e}"));
        let skew = run(&r, &braced_bay(&r, [0.0; 3], true)).unwrap_or_else(|e| panic!("{name}, turned: {e}"));
        assert_same(name, &skew, &straight, 1e-6);
    }
}

/// A column that is pinned about one axis at its foot, drawn as it is, rolled onto its other axis
/// with the sections and the release swapped, and with the same axes given as a vector that
/// carries the round-off of cos 90°.
#[test]
fn a_member_rolled_by_a_quarter_turn_keeps_its_hinge() {
    let column = |drawn: &str| {
        let mut member = json!({"id": 1, "type": "frame", "nodeI": 1, "nodeJ": 2, "materialId": 1, "sectionId": if drawn == "as it is" { 1 } else { 2 }});
        match drawn {
            "as it is" => member["releaseMyStart"] = json!(true),
            _ => member["releaseMzStart"] = json!(true),
        }
        match drawn {
            "rolled" => member["rollAngle"] = json!(90.0),
            "rolled back" => member["rollAngle"] = json!(-270.0),
            "given" => { let y = given_axis(); member["localYx"] = json!(y[0]); member["localYy"] = json!(y[1]); member["localYz"] = json!(y[2]); }
            _ => {}
        }
        serde_json::from_value::<SolverInput3D>(json!({
            "nodes": {"1": {"id": 1, "x": 0.0, "y": 0.0, "z": 0.0}, "2": {"id": 2, "x": 0.0, "y": 0.0, "z": 3.0}, "3": {"id": 3, "x": 4.0, "y": 0.0, "z": 3.0}, "4": {"id": 4, "x": 0.0, "y": 5.0, "z": 3.0}},
            "materials": {"1": {"id": 1, "e": 200_000.0, "nu": 0.3}},
            "sections": {"1": {"id": 1, "a": 0.01, "iy": 2e-5, "iz": 8e-5, "j": 1e-5}, "2": {"id": 2, "a": 0.01, "iy": 8e-5, "iz": 2e-5, "j": 1e-5}},
            "elements": {"1": member, "2": {"id": 2, "type": "frame", "nodeI": 2, "nodeJ": 3, "materialId": 1, "sectionId": 1}, "3": {"id": 3, "type": "frame", "nodeI": 2, "nodeJ": 4, "materialId": 1, "sectionId": 1}},
            "supports": {"1": {"nodeId": 1, "rx": true, "ry": true, "rz": true, "rrx": false, "rry": false, "rrz": true},
                         "3": {"nodeId": 3, "rx": false, "ry": true, "rz": true, "rrx": true, "rry": false, "rrz": false},
                         "4": {"nodeId": 4, "rx": true, "ry": false, "rz": true, "rrx": false, "rry": true, "rrz": false}},
            "loads": [{"type": "nodal", "data": {"nodeId": 2, "fx": 10.0, "fy": 7.0, "fz": -40.0, "mx": 0.0, "my": 0.0, "mz": 0.0}}],
        })).unwrap()
    };
    /// The local y of the column rolled by 90°, as a program that works in radians writes it.
    fn given_axis() -> [f64; 3] {
        let (s, c) = std::f64::consts::FRAC_PI_2.sin_cos();
        let (_, y, z) = dedaliano_engine::element::compute_local_axes_3d(0.0, 0.0, 0.0, 0.0, 0.0, 3.0, None, None, None, None, false);
        std::array::from_fn(|i| c * y[i] + s * z[i])
    }
    let tip = |drawn: &str| {
        let r = solve_3d(&column(drawn)).unwrap_or_else(|e| panic!("{drawn}: {e}"));
        let d = r.displacements.iter().find(|d| d.node_id == 2).unwrap();
        [d.ux, d.uy, d.uz, d.rx, d.ry, d.rz]
    };
    let want = tip("as it is");
    assert!(want[0].abs() > 1e-6 && want[1].abs() > 1e-6);
    for drawn in ["rolled", "rolled back", "given"] {
        for (a, b) in tip(drawn).iter().zip(want) { assert!((a - b).abs() < 1e-12, "{drawn}: {a} vs {b}"); }
    }
}
