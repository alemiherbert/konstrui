
## 1 Beams and frames (closed form)
- Cantilever, tip load, 1 element | tip deflection (exact -0.0106667) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Cantilever, tip load, 1 element | tip rotation (exact 0.004) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Cantilever, tip load, 1 element | base moment (exact -40) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 1.0097419586828952e-32, reac 1.0293377099453344e-32
  - field error Kratos: disp 1.6263032587282564e-16, reac 3.5527136788004996e-16
  - field error Kratos (+end moments): disp 1.6263032587282564e-16, reac 3.5527136788004996e-16
  - field error Stabileo: disp 8.131516293641282e-16, reac 1.0658141036401498e-15
  - field error OpenSees: disp 6.505213034913026e-16, reac 7.105427357600999e-16
- Simply supported, UDL, 2 elements | mid-span deflection (exact -0.032) | PyNite: 0 | Kratos: +20% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Simply supported, UDL, 2 elements | end rotation (exact 0.0128) | PyNite: 0 | Kratos: -25% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Simply supported, UDL, 2 elements | reaction (exact 48) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 7.894525508999271e-33, reac 2.9605947323337506e-16
  - field error Kratos: disp 0.19999999999999998, reac 6.767073673905716e-16
  - field error Kratos (+end moments): disp 2.1684043449710089e-16, reac 1.1842378929335002e-15
  - field error Stabileo: disp 6.505213034913027e-16, reac 5.921189464667501e-16
  - field error OpenSees: disp 4.3368086899420177e-16, reac 2.9605947323337506e-16
- Simply supported, UDL, 8 elements | mid-span deflection (exact -0.032) | PyNite: 0 | Kratos: +1.25% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Simply supported, UDL, 8 elements | end rotation (exact 0.0128) | PyNite: 0 | Kratos: -1.56% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Simply supported, UDL, 8 elements | reaction (exact 48) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 2.3852447794681184e-15, reac 2.8421709430403604e-14
  - field error Kratos: disp 0.012499999999993464, reac 2.2500519965736186e-14
  - field error Kratos (+end moments): disp 6.6136332521616015e-15, reac 1.8947806286935736e-14
  - field error Stabileo: disp 1.149254302834639e-14, reac 3.315866100213754e-14
  - field error OpenSees: disp 1.3877787807814507e-14, reac 1.3322676295501689e-14
- Fixed-fixed, UDL, 4 elements | mid-span deflection (exact -0.003375) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Fixed-fixed, UDL, 4 elements | end moment (exact 60) | PyNite: 0 | Kratos: -6.25% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 1.927470528863117e-16, reac 3.5527136788004987e-16
  - field error Kratos: disp 1.0279842820603292e-15, reac 0.06250000000000056
  - field error Kratos (+end moments): disp 1.0279842820603292e-15, reac 7.105427357600997e-16
  - field error Stabileo: disp 8.99486246802788e-16, reac 8.289665250534497e-16
  - field error OpenSees: disp 7.709882115452468e-16, reac 4.736951571733998e-16
- Propped cantilever, UDL | prop reaction (exact 45) | PyNite: 0 | Kratos: +2.08% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Propped cantilever, UDL | fixed-end moment (exact 90) | PyNite: 0 | Kratos: -6.25% | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 2.3129646346357415e-15, reac 1.7368822429691327e-15
  - field error Kratos: disp 0.035156249999999514, reac 0.062499999999999806
  - field error Kratos (+end moments): disp 5.139921410301648e-16, reac 3.1579677144893323e-16
  - field error Stabileo: disp 3.8549410577262356e-16, reac 6.315935428978665e-16
  - field error OpenSees: disp 1.1564823173178707e-15, reac 6.315935428978665e-16
- Cantilever in torsion | twist (exact 0.00121875) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp nan, reac 0.0
  - field error Kratos: disp nan, reac 1.5e-323
  - field error Kratos (+end moments): disp nan, reac 1.5e-323
  - field error Stabileo: disp nan, reac 1.7763568394002506e-16
  - field error OpenSees: disp nan, reac 0.0
- Deep cantilever, shear deformation | tip deflection incl. shear (exact -0.00802264) | PyNite: +21.6% | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
- Deep cantilever, shear deformation | bending part only (Euler-Bernoulli) (exact -0.00628931) | PyNite: - | Kratos: - | Stabileo: - | OpenSees: - | Kratos (+end moments): - | numpy reference: -
  - field error PyNite: disp 0.2160551897146433, reac 9.09494701772929e-16
  - field error Kratos: disp 2.1622846713727857e-16, reac 3.268985905720004e-06
  - field error Kratos (+end moments): disp 2.1622846713727857e-16, reac 3.268985905720004e-06
  - field error Stabileo: disp 1.5135992699609501e-15, reac 1.818989403545858e-15
  - field error OpenSees: disp 2.1622846713727857e-16, reac 2.2737367544323226e-16
- Beam on a spring support | mid-span deflection on spring (exact -0.00423529) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 4.0958748738341264e-16, reac 9.436895709313829e-16
  - field error Kratos: disp 2.0479374369170632e-16, reac 7.549516567451063e-16
  - field error Kratos (+end moments): disp 2.0479374369170632e-16, reac 7.549516567451063e-16
  - field error Stabileo: disp 0.0, reac 7.549516567451063e-16
  - field error OpenSees: disp 4.0958748738341264e-16, reac 1.5099033134902127e-15
- Two spans with internal hinge (Gerber) | end reaction (exact 12.5) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 5.131853253569862e-17, reac 5.092222939614052e-16
  - field error Kratos: disp 0.13333333333333328, reac 0.1041666666666666
  - field error Kratos (+end moments): disp 0.0, reac 3.789561257387201e-16
  - field error Stabileo: disp 2.7000623958883807e-15, reac 1.1368683772161603e-15
  - field error OpenSees: disp 4.263256414560601e-16, reac 7.579122514774402e-16
- Pin-jointed truss bridge | support reaction (exact 75) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 1.107149463039345e-15, reac 6.0632980118194754e-15
  - field error Kratos: disp 2.435728818686559e-15, reac 6.08135166954239e-06
  - field error Kratos (+end moments): disp 2.435728818686559e-15, reac 6.08135166954239e-06
  - field error Stabileo: disp 7.971476133883284e-15, reac 7.958078640513061e-15
  - field error OpenSees: disp 1.992869033470821e-15, reac 5.589602854646079e-15
- L-shaped cantilever (bending + torsion) | tip deflection (bending + torsion) (exact -0.0155833) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 4.3414469880061245e-14, reac 6.205406558971508e-14
  - field error Kratos: disp 3.11693629908132e-15, reac 9.237055564881252e-15
  - field error Kratos (+end moments): disp 3.11693629908132e-15, reac 9.237055564881252e-15
  - field error Stabileo: disp 4.786723602160599e-15, reac 9.237055564881252e-15
  - field error OpenSees: disp 1.2245106889248044e-15, reac 2.6053233644536863e-15
- Sloping rafter, vertical UDL | vertical reaction (exact 15.8114) | PyNite: 0 | Kratos: 0 | Stabileo: 0 | OpenSees: 0 | Kratos (+end moments): 0 | numpy reference: 0
  - field error PyNite: disp 1.1469246122160784e-14, reac 1.9414398755865286e-14
  - field error Kratos: disp 0.04998667022127859, reac 2.0643131505810904e-06
  - field error Kratos (+end moments): disp 4.6246960170003165e-15, reac 2.1793044100511986e-06
  - field error Stabileo: disp 3.0338005871522073e-14, reac 3.7056074252985347e-14
  - field error OpenSees: disp 2.7748176102001897e-15, reac 6.235240240192196e-15

## 2 Second-order (P-delta) column
- Cantilever column, P = 0.1 Pcr, 1 element(s) | tip drift (exact 0.00231177) | PyNite: -0.00733% | Kratos (corotational): -0.0282% | Stabileo: -0.00733% | Stabileo (corotational): -1.83% | OpenSees (P-delta transf): -1.81% | OpenSees (corotational): -1.83% | first-order (no P-delta): -9.88%
- Cantilever column, P = 0.1 Pcr, 2 element(s) | tip drift (exact 0.00231177) | PyNite: -0.000555% | Kratos (corotational): -0.0214% | Stabileo: -0.000555% | Stabileo (corotational): -0.561% | OpenSees (P-delta transf): -0.54% | OpenSees (corotational): -0.561% | first-order (no P-delta): -9.88%
- Cantilever column, P = 0.1 Pcr, 4 element(s) | tip drift (exact 0.00231177) | PyNite: -3.62e-05% | Kratos (corotational): -0.0209% | Stabileo: -3.62e-05% | Stabileo (corotational): -0.162% | OpenSees (P-delta transf): -0.141% | OpenSees (corotational): -0.162% | first-order (no P-delta): -9.88%
- Cantilever column, P = 0.1 Pcr, 10 element(s) | tip drift (exact 0.00231177) | PyNite: -9.36e-07% | Kratos (corotational): -0.0208% | Stabileo: -9.36e-07% | Stabileo (corotational): -0.0436% | OpenSees (P-delta transf): -0.0228% | OpenSees (corotational): -0.0436% | first-order (no P-delta): -9.88%
- Cantilever column, P = 0.3 Pcr, 1 element(s) | tip drift (exact 0.0029642) | PyNite: -0.0869% | Kratos (corotational): -0.159% | Stabileo: -0.0869% | Stabileo (corotational): -6.76% | OpenSees (P-delta transf): -6.69% | OpenSees (corotational): -6.76% | first-order (no P-delta): -29.7%
- Cantilever column, P = 0.3 Pcr, 2 element(s) | tip drift (exact 0.0029642) | PyNite: -0.00645% | Kratos (corotational): -0.0782% | Stabileo: -0.00645% | Stabileo (corotational): -2.13% | OpenSees (P-delta transf): -2.06% | OpenSees (corotational): -2.13% | first-order (no P-delta): -29.7%
- Cantilever column, P = 0.3 Pcr, 4 element(s) | tip drift (exact 0.0029642) | PyNite: -0.000418% | Kratos (corotational): -0.0722% | Stabileo: -0.000418% | Stabileo (corotational): -0.612% | OpenSees (P-delta transf): -0.54% | OpenSees (corotational): -0.612% | first-order (no P-delta): -29.7%
- Cantilever column, P = 0.3 Pcr, 10 element(s) | tip drift (exact 0.0029642) | PyNite: -1.08e-05% | Kratos (corotational): -0.0718% | Stabileo: -1.08e-05% | Stabileo (corotational): -0.159% | OpenSees (P-delta transf): -0.0876% | OpenSees (corotational): -0.159% | first-order (no P-delta): -29.7%
- Cantilever column, P = 0.6 Pcr, 1 element(s) | tip drift (exact 0.00516503) | PyNite: -0.628% | Kratos (corotational): -0.832% | Stabileo: -0.628% | Stabileo (corotational): -20.5% | OpenSees (P-delta transf): -20.4% | OpenSees (corotational): -20.5% | first-order (no P-delta): -59.7%
- Cantilever column, P = 0.6 Pcr, 2 element(s) | tip drift (exact 0.00516503) | PyNite: -0.0455% | Kratos (corotational): -0.252% | Stabileo: -0.0455% | Stabileo (corotational): -7.07% | OpenSees (P-delta transf): -6.88% | OpenSees (corotational): -7.07% | first-order (no P-delta): -59.7%
- Cantilever column, P = 0.6 Pcr, 4 element(s) | tip drift (exact 0.00516503) | PyNite: -0.00293% | Kratos (corotational): -0.21% | Stabileo: -0.00293% | Stabileo (corotational): -2.07% | OpenSees (P-delta transf): -1.87% | OpenSees (corotational): -2.07% | first-order (no P-delta): -59.7%
- Cantilever column, P = 0.6 Pcr, 10 element(s) | tip drift (exact 0.00516503) | PyNite: -7.57e-05% | Kratos (corotational): -0.207% | Stabileo: -7.57e-05% | Stabileo (corotational): -0.512% | OpenSees (P-delta transf): -0.306% | OpenSees (corotational): -0.512% | first-order (no P-delta): -59.7%
- Cantilever column, P = 0.9 Pcr, 1 element(s) | tip drift (exact 0.0205651) | PyNite: -5.59% | Kratos (corotational): -6.45% | Stabileo: -5.59% | Stabileo (corotational): -72.8% | OpenSees (P-delta transf): -61% | OpenSees (corotational): -61.2% | first-order (no P-delta): -89.9%
- Cantilever column, P = 0.9 Pcr, 2 element(s) | tip drift (exact 0.0205651) | PyNite: -0.411% | Kratos (corotational): -1.38% | Stabileo: -0.411% | Stabileo (corotational): -31.3% | OpenSees (P-delta transf): -30.9% | OpenSees (corotational): -31.3% | first-order (no P-delta): -89.9%
- Cantilever column, P = 0.9 Pcr, 4 element(s) | tip drift (exact 0.0205651) | PyNite: -0.0265% | Kratos (corotational): -1% | Stabileo: -0.0265% | Stabileo (corotational): -11.1% | OpenSees (P-delta transf): -10.3% | OpenSees (corotational): -11.1% | first-order (no P-delta): -89.9%
- Cantilever column, P = 0.9 Pcr, 10 element(s) | tip drift (exact 0.0205651) | PyNite: -0.000683% | Kratos (corotational): -0.975% | Stabileo: -0.000683% | Stabileo (corotational): -2.75% | OpenSees (P-delta transf): -1.81% | OpenSees (corotational): -2.75% | first-order (no P-delta): -89.9%

## 2b Second-order portal frame
- Fixed-base portal, P = 1500 kN per column, 1 element(s) per member | sway (vs 20-element converged) (exact 0.00267043) | PyNite: -7.48% | Kratos (corotational): +0.117% | Stabileo: +0.243% | OpenSees (P-delta transf): -0.993% | OpenSees (corotational): -1.12% | OpenSees ElasticTimoshenkoBeam + P-delta (ignored): -9.84% | first-order (no P-delta): -9.84%
- Fixed-base portal, P = 1500 kN per column, 2 element(s) per member | sway (vs 20-element converged) (exact 0.00267043) | PyNite: -7.47% | Kratos (corotational): +0.0243% | Stabileo: +0.15% | OpenSees (P-delta transf): -0.666% | OpenSees (corotational): -0.798% | OpenSees ElasticTimoshenkoBeam + P-delta (ignored): -9.84% | first-order (no P-delta): -9.84%
- Fixed-base portal, P = 1500 kN per column, 4 element(s) per member | sway (vs 20-element converged) (exact 0.00267043) | PyNite: -7.47% | Kratos (corotational): +0.00595% | Stabileo: +0.13% | OpenSees (P-delta transf): -0.111% | OpenSees (corotational): -0.243% | OpenSees ElasticTimoshenkoBeam + P-delta (ignored): -9.84% | first-order (no P-delta): -9.84%
- Same portal without shear deformation, 1 element(s) per member | sway (vs 20-element converged) (exact 0.00247095) | PyNite: -0.00746% | Kratos (corotational): -0.141% | Stabileo: -0.00779% | OpenSees (P-delta transf): -1.15% | OpenSees (corotational): -1.28%
- Same portal without shear deformation, 4 element(s) per member | sway (vs 20-element converged) (exact 0.00247095) | PyNite: +0.000174% | Kratos (corotational): -0.132% | Stabileo: -0.000155% | OpenSees (P-delta transf): -0.24% | OpenSees (corotational): -0.371%

## 3 Elastic critical load (buckling)
- Euler column, pinned, 1 element(s) | critical load factor (exact 7895.68) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +21.6% | Stabileo: +21.6% | OpenSees: n/a (no mode returned (list index out of range))
- Euler column, pinned, 2 element(s) | critical load factor (exact 7895.68) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.752% | Stabileo: +0.752% | OpenSees: +21.6%
- Euler column, pinned, 4 element(s) | critical load factor (exact 7895.68) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.0512% | Stabileo: +0.0512% | OpenSees: +5.24%
- Euler column, pinned, 8 element(s) | critical load factor (exact 7895.68) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.00327% | Stabileo: +0.00328% | OpenSees: +1.29%
- Euler column, cantilever, 1 element(s) | critical load factor (exact 1973.92) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.752% | Stabileo: +0.752% | OpenSees: +21.6%
- Euler column, cantilever, 2 element(s) | critical load factor (exact 1973.92) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.0512% | Stabileo: +0.0512% | OpenSees: +5.24%
- Euler column, cantilever, 4 element(s) | critical load factor (exact 1973.92) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.00328% | Stabileo: +0.00328% | OpenSees: +1.29%
- Euler column, cantilever, 8 element(s) | critical load factor (exact 1973.92) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.000203% | Stabileo: +0.000206% | OpenSees: +0.322%
- Euler column, fixed, 1 element(s) | critical load factor (exact 31582.7) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: n/a (no mode returned (list index out of range)) | Stabileo: n/a (RuntimeError: buckling3d: analysis_failed: No positive buckl) | OpenSees: n/a (no mode returned (list index out of range))
- Euler column, fixed, 2 element(s) | critical load factor (exact 31582.7) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +1.32% | Stabileo: +1.32% | OpenSees: +21.6%
- Euler column, fixed, 4 element(s) | critical load factor (exact 31582.7) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.752% | Stabileo: +0.752% | OpenSees: +21.6%
- Euler column, fixed, 8 element(s) | critical load factor (exact 31582.7) | PyNite: n/a (no linear buckling analysis in PyNite) | Kratos: +0.0512% | Stabileo: +0.0512% | OpenSees: +5.24%

## 4 Natural frequencies
- Cantilever, 2 elements | f1 (exact 17.6535) | PyNite: n/a (TypeError: Cannot use scipy.linalg.eigh for sparse A with k ) | Kratos (consistent mass): -0.097% | Kratos (lumped mass): n/a (spurious repeated roots with 2 elements (zero rotary mass)) | Stabileo: +0.0484% | OpenSees: +0.0484%
- Cantilever, 2 elements | f2 (exact 110.633) | PyNite: n/a (TypeError: Cannot use scipy.linalg.eigh for sparse A with k ) | Kratos (consistent mass): -0.18% | Kratos (lumped mass): n/a (spurious repeated roots with 2 elements (zero rotary mass)) | Stabileo: +0.849% | OpenSees: +0.849%
- Cantilever, 2 elements | f3 (exact 309.775) | PyNite: n/a (TypeError: Cannot use scipy.linalg.eigh for sparse A with k ) | Kratos (consistent mass): +4.47% | Kratos (lumped mass): n/a (spurious repeated roots with 2 elements (zero rotary mass)) | Stabileo: +4.47% | OpenSees: +4.47%
- Cantilever, 10 elements | f1 (exact 17.6535) | PyNite: +9.28e-05% | Kratos (consistent mass): -0.145% | Kratos (lumped mass): -0.457% | Stabileo: +9.28e-05% | OpenSees: +9.28e-05%
- Cantilever, 10 elements | f2 (exact 110.633) | PyNite: +0.00332% | Kratos (consistent mass): -0.995% | Kratos (lumped mass): -1.56% | Stabileo: +0.00332% | OpenSees: +0.00332%
- Cantilever, 10 elements | f3 (exact 309.775) | PyNite: +0.0255% | Kratos (consistent mass): -2.31% | Kratos (lumped mass): -2.55% | Stabileo: +0.0255% | OpenSees: +0.0255%
- Simply supported beam, 10 elements | f1 (exact 22.0241) | PyNite: +0.000675% | Kratos (consistent mass): -0.136% | Kratos (lumped mass): -0.000692% | Stabileo: +0.000675% | OpenSees: +0.000675%
- Simply supported beam, 10 elements | f2 (exact 88.0963) | PyNite: +0.0107% | Kratos (consistent mass): -0.533% | Kratos (lumped mass): -0.0119% | Stabileo: +0.0107% | OpenSees: +0.0107%
- Simply supported beam, 10 elements | f3 (exact 198.217) | PyNite: +0.0534% | Kratos (consistent mass): -1.16% | Kratos (lumped mass): -0.0673% | Stabileo: +0.0534% | OpenSees: +0.0534%
- 3-storey shear building, lumped masses | f1 (exact 1.49889) | PyNite: -0.00509% | Kratos (consistent mass): -0.00509% | Kratos (lumped mass): -0.00509% | Stabileo: -0.00509% | OpenSees: -0.00509%
- 3-storey shear building, lumped masses | f2 (exact 4.19979) | PyNite: -0.00355% | Kratos (consistent mass): -0.00355% | Kratos (lumped mass): -0.00355% | Stabileo: -0.00355% | OpenSees: -0.00355%
- 3-storey shear building, lumped masses | f3 (exact 6.06888) | PyNite: -0.000644% | Kratos (consistent mass): -29.4% | Kratos (lumped mass): -29.4% | Stabileo: -0.000644% | OpenSees: -0.000644%

## 5 Plates and shells
- Simply supported square plate, 4x4 mesh | centre deflection (exact -0.0591478) | PyNite: +0.366% | Kratos thin shell: +0.408% | Stabileo: +2.2% | OpenSees ShellMITC4: +2.2% | OpenSees ShellDKGQ: +0.408%
- Clamped square plate, 4x4 mesh | centre deflection (exact -0.0184231) | PyNite: -15.6% | Kratos thin shell: -15.4% | Stabileo: +4.1% | OpenSees ShellMITC4: +4.1% | OpenSees ShellDKGQ: -15.4%
- Scordelis-Lo roof, 4x4 mesh | free-edge mid-span vertical deflection (exact -0.3024) | PyNite: +5.63% | Kratos thin shell: -10.7% | Stabileo: -4.55% | OpenSees ShellMITC4: +8.27% | OpenSees ShellDKGQ: -5%
- Simply supported square plate, 8x8 mesh | centre deflection (exact -0.0591478) | PyNite: +0.0164% | Kratos thin shell: +0.0575% | Stabileo: +0.389% | OpenSees ShellMITC4: +0.389% | OpenSees ShellDKGQ: +0.0575%
- Clamped square plate, 8x8 mesh | centre deflection (exact -0.0184231) | PyNite: -4.45% | Kratos thin shell: -4.28% | Stabileo: +0.962% | OpenSees ShellMITC4: +0.962% | OpenSees ShellDKGQ: -4.28%
- Scordelis-Lo roof, 8x8 mesh | free-edge mid-span vertical deflection (exact -0.3024) | PyNite: +2.76% | Kratos thin shell: -2.1% | Stabileo: -0.655% | OpenSees ShellMITC4: +3.6% | OpenSees ShellDKGQ: -0.553%
- Simply supported square plate, 16x16 mesh | centre deflection (exact -0.0591478) | PyNite: -0.0394% | Kratos thin shell: +0.012% | Stabileo: -0.0727% | OpenSees ShellMITC4: -0.0727% | OpenSees ShellDKGQ: +0.012%
- Clamped square plate, 16x16 mesh | centre deflection (exact -0.0184231) | PyNite: -1.27% | Kratos thin shell: -1.09% | Stabileo: +0.093% | OpenSees ShellMITC4: +0.093% | OpenSees ShellDKGQ: -1.09%
- Scordelis-Lo roof, 16x16 mesh | free-edge mid-span vertical deflection (exact -0.3024) | PyNite: +1.18% | Kratos thin shell: -0.0544% | Stabileo: -0.000512% | OpenSees ShellMITC4: +1.34% | OpenSees ShellDKGQ: +0.339%
- Simply supported square plate, 32x32 mesh | centre deflection (exact -0.0591478) | PyNite: -0.115% | Kratos thin shell: +0.00281% | Stabileo: -0.303% | OpenSees ShellMITC4: -0.303% | OpenSees ShellDKGQ: +0.00281%
- Clamped square plate, 32x32 mesh | centre deflection (exact -0.0184231) | PyNite: -0.456% | Kratos thin shell: -0.275% | Stabileo: -0.126% | OpenSees ShellMITC4: -0.126% | OpenSees ShellDKGQ: -0.275%
- Scordelis-Lo roof, 32x32 mesh | free-edge mid-span vertical deflection (exact -0.3024) | PyNite: +0.597% | Kratos thin shell: +0.45% | Stabileo: +0.0729% | OpenSees ShellMITC4: +0.621% | OpenSees ShellDKGQ: +0.548%

## 6 Buildings (vs independent reference)
- B1 3-storey 2x2 bays (36 nodes, 63 members)
    PyNite: {'disp': 1.6085251079862616e-14, 'reac': 1.1241620188665537e-15, 'seconds': 0.04128432900000689, 'roof_drift': 0.008465879219918296}
    Kratos: {'disp': 0.019027621707846828, 'reac': 0.04705828593472286, 'seconds': 0.03204903799996828, 'roof_drift': 0.008304793672697826}
    Kratos (+end moments): {'disp': 2.7662533704222334e-14, 'reac': 2.2620127795489177e-07, 'seconds': 0.032736564999993334, 'roof_drift': 0.008465879219918598}
    Stabileo: {'disp': 8.954464613885304e-14, 'reac': 2.930260556530833e-15, 'seconds': 0.008795800999962466, 'roof_drift': 0.008465879219918345}
    OpenSees: {'disp': 6.147229712049407e-14, 'reac': 2.012745967602984e-15, 'seconds': 0.014242783000042891, 'roof_drift': 0.008465879219918336}
    numpy reference: {'seconds': 0.008476864999977352, 'roof_drift': 0.008465879219918426}
- B2 10-storey 5x4 bays (330 nodes, 790 members)
    PyNite: {'disp': 2.369253855721562e-13, 'reac': 1.2375582199914544e-14, 'seconds': 0.5286580290000416, 'roof_drift': 0.04404802974689126}
    Kratos: {'disp': 0.04820935327983557, 'reac': 0.017663253823334914, 'seconds': 0.13358572599997842, 'roof_drift': 0.041924502719544704}
    Kratos (+end moments): {'disp': 2.6433563629659455e-13, 'reac': 1.0738062196148154e-07, 'seconds': 0.15397987799997281, 'roof_drift': 0.044048029746898205}
    Stabileo: {'disp': 2.2463803179913217e-13, 'reac': 6.600310506621091e-15, 'seconds': 0.12509862799998928, 'roof_drift': 0.044048029746893994}
    OpenSees: {'disp': 2.1061784608375856e-13, 'reac': 6.765318269286618e-15, 'seconds': 0.09012096099996825, 'roof_drift': 0.044048029746892946}
    numpy reference: {'seconds': 0.1152629570000272, 'roof_drift': 0.04404802974689317}
- B3 L-shaped 6-storey with set-back and sloped roof (141 nodes, 302 members)
    PyNite: {'disp': 1.5343212989644426e-13, 'reac': 6.7566560356034695e-15, 'seconds': 0.29776573799995276, 'roof_drift': 0.036315286821590693}
    Kratos: {'disp': 0.09044776260057419, 'reac': 0.03427082613276763, 'seconds': 0.07026754600002505, 'roof_drift': 0.03482013887082063}
    Kratos (+end moments): {'disp': 4.052671824537463e-13, 'reac': 2.1198384218602118e-07, 'seconds': 0.07513355300000057, 'roof_drift': 0.03631528682160913}
    Stabileo: {'disp': 1.9317544623325672e-13, 'reac': 5.434885198638541e-15, 'seconds': 0.04324104500000203, 'roof_drift': 0.03631528682160142}
    OpenSees: {'disp': 2.5852262982551567e-13, 'reac': 7.466104919341834e-15, 'seconds': 0.038828108000018347, 'roof_drift': 0.036315286821603794}
    numpy reference: {'seconds': 0.061256524000043555, 'roof_drift': 0.03631528682159441}
- B4 braced 8-storey, pinned beams, X-bracing, no floor diaphragm (144 nodes, 384 members)
    PyNite: {'disp': 1.355550420236672e-11, 'reac': 1.884669390247754e-12, 'seconds': 0.26834160499998916, 'roof_drift': 1.8999136592272339}
    Kratos: {'disp': 1.164840497940018e-11, 'reac': 1.8096215868400705e-06, 'seconds': 0.0744835250000051, 'roof_drift': 1.8999136592234664}
    Kratos (+end moments): {'disp': 1.164840497940018e-11, 'reac': 1.8096215868400705e-06, 'seconds': 0.09150022000000035, 'roof_drift': 1.8999136592234664}
    Stabileo: {'disp': 7.1756390545225916e-12, 'reac': 1.097853121543515e-12, 'seconds': 0.04429802699996799, 'roof_drift': 1.899913659207897}
    OpenSees: {'disp': 7.308053775666181e-12, 'reac': 1.1720337831568696e-12, 'seconds': 0.042492838000043776, 'roof_drift': 1.8999136592124293}
    numpy reference: {'seconds': 0.060418251000044165, 'roof_drift': 1.899913659201481}
- B5 10-storey 5x4 with shear deformation (330 nodes, 790 members)
    PyNite: {'disp': 0.03288024055456302, 'reac': 0.001262722058849395, 'seconds': 0.5153451019999693, 'roof_drift': 0.04404802974689126}
    Kratos: {'disp': 0.044482953492472325, 'reac': 0.017868194079912546, 'seconds': 0.1314310580000324, 'roof_drift': 0.0435097800422267}
    Kratos (+end moments): {'disp': 3.627521411054542e-13, 'reac': 2.9823858853404238e-06, 'seconds': 0.14900944100003244, 'roof_drift': 0.04553532582306626}
    Stabileo: {'disp': 4.940316914362035e-13, 'reac': 1.6006391200537138e-14, 'seconds': 0.12801395600001797, 'roof_drift': 0.04553532582305977}
    OpenSees: {'disp': 4.780312819356479e-13, 'reac': 1.6171405542810716e-14, 'seconds': 0.10377151900001991, 'roof_drift': 0.04553532582306673}
    numpy reference: {'seconds': 0.11433040600002187, 'roof_drift': 0.04553532582306459}
- B6 20-storey 10x10 bays (large) (2541 nodes, 6820 members)
    PyNite: {'disp': 2.747636250690144e-12, 'reac': 7.969086800880133e-14, 'seconds': 6.8895519900000295, 'roof_drift': 0.09033516128041999}
    Kratos: {'disp': 0.011152541742776542, 'reac': 0.013186961702285388, 'seconds': 1.8985774409999863, 'roof_drift': 0.08964019874309936}
    Kratos (+end moments): {'disp': 7.972605621145264e-13, 'reac': 6.27828621647215e-08, 'seconds': 2.137619306999966, 'roof_drift': 0.09033516128061445}
    Stabileo: {'disp': 6.376958820160666e-13, 'reac': 3.472008772167693e-14, 'seconds': 3.666907679000019, 'roof_drift': 0.09033516128069508}
    OpenSees: {'disp': 6.094132535330063e-13, 'reac': 2.7280068924174733e-14, 'seconds': 1.848746876000007, 'roof_drift': 0.09033516128068926}
    numpy reference: {'seconds': 1.9584959189999722, 'roof_drift': 0.09033516128064097}

## 7 Buildings, second order and modal (engine vs engine)
- B2 10-storey, P-delta roof drift (x)
    PyNite: {'roof_drift_x': 0.058018030645322835, 'seconds': 0.6921632390000241}
    Kratos (corotational): {'roof_drift_x': 0.05782555192950332, 'seconds': 0.7737888329999691}
    Stabileo: {'roof_drift_x': 0.05802252757108728, 'seconds': 0.18111235899999656}
    Stabileo (corotational): {'roof_drift_x': 0.05723249700585158, 'seconds': 0.6582781190000446}
    OpenSees (P-delta transf): {'roof_drift_x': 0.05742379111995049, 'seconds': 0.1558512139999948}
    OpenSees (corotational): {'roof_drift_x': 0.05723209207424551, 'seconds': 0.7215850479999517}
    first-order: {'roof_drift_x': 0.04404802974689317}
- B2 10-storey, first 6 frequencies (Hz), 20 t per floor node + member mass
    PyNite: {'freqs': [0.22107873576696244, 0.22816755247770681, 0.22995927985814177, 0.2851234237976876, 0.3145277467464581, 0.3899005718317353], 'seconds': 0.48694648700001153}
    Kratos (consistent mass): {'freqs': [0.22107868013185958, 0.2281672528258325, 0.22995921387162968, 0.28512320999681373, 0.3145272317936276, 0.38989913128078973], 'seconds': 0.13635751600003232}
    Kratos (lumped mass): {'freqs': [0.22107660861442455, 0.22809561019943517, 0.22995509428316624, 0.28509333548707727, 0.3143321498663828, 0.3896180675887059], 'seconds': 0.134847351000019}
    Stabileo: {'freqs': [0.22107872056674177, 0.22816730967105883, 0.22995925515153884, 0.28512328803026604, 0.3145273550986938, 0.3898993442366186], 'seconds': 0.21518977900001346}
    OpenSees: {'freqs': [0.22107873576700804, 0.22816755247768591, 0.22995927985804546, 0.28512342379769007, 0.31452774674637357, 0.38990057183177296], 'seconds': 0.41458825900002694}
- Slab on beams and columns, 2x2 bays, 4x4 quads per bay
    PyNite: {'slab_centre_deflection': -0.004141452052905489, 'seconds': 0.08895958699997664}
    Kratos thin shell: {'slab_centre_deflection': -0.0041148037281832, 'seconds': 0.04601503499998216}
    Stabileo: {'slab_centre_deflection': -0.003454869281370593, 'seconds': 0.01632860099999789}
    OpenSees ShellMITC4: {'slab_centre_deflection': -0.003454825891249761, 'seconds': 0.024381721999986894}
    OpenSees ShellDKGQ: {'slab_centre_deflection': -0.004114752270702403, 'seconds': 0.02828020499998729}
- Slab on beams and columns, 2x2 bays, 8x8 quads per bay
    PyNite: {'slab_centre_deflection': -0.0042552165111196675, 'seconds': 0.28992015100004664}
    Kratos thin shell: {'slab_centre_deflection': -0.00422888584833603, 'seconds': 0.11013100100001338}
    Stabileo: {'slab_centre_deflection': -0.004099170904482765, 'seconds': 0.0589277230000107}
    OpenSees ShellMITC4: {'slab_centre_deflection': -0.004099134704940855, 'seconds': 0.06474847700002329}
    OpenSees ShellDKGQ: {'slab_centre_deflection': -0.0042288526054739895, 'seconds': 0.08195323000001054}
- Slab on beams and columns, 2x2 bays, 16x16 quads per bay
    PyNite: {'slab_centre_deflection': -0.004276505139721268, 'seconds': 1.1986703890000285}
    Kratos thin shell: {'slab_centre_deflection': -0.004250262063968682, 'seconds': 0.3314356970000176}
    Stabileo: {'slab_centre_deflection': -0.00424539791926514, 'seconds': 0.3125154200000111}
    OpenSees ShellMITC4: {'slab_centre_deflection': -0.004245374274952565, 'seconds': 0.24132814099999678}
    OpenSees ShellDKGQ: {'slab_centre_deflection': -0.0042502463918259945, 'seconds': 0.3117547929999773}
