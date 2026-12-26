#[test]
fn issue_1490_navier_cases_have_individual_accuracy_bounds() {
    let data: serde_json::Value =
        serde_json::from_str(include_str!("benchmarks/navier_plate.json")).unwrap();
    for case in data["cases"].as_array().unwrap() {
        let bound = case["tolerance_relative"]
            .as_f64()
            .expect("each Navier case needs its measured bound");
        assert!(bound < data["parameters"]["tolerance_relative"].as_f64().unwrap());
    }
}
