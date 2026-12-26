# Benchmark results

Measured on 2026-12-26 on a Linux cloud machine (4 cores, 15 GB), release builds, with
`dotnet run -c Release --project clients/dotnet/bench/Konstrui.Engine.Bench`. Models are regular
concrete building frames (6 m bays, 3.5 m storeys, every member split in two) under gravity and
wind, solved with `linear3d`. Times are medians of 5 runs (one run for the two largest).

"Overhead" is everything that is not the engine's own solve: building the JSON in C#, the pipe,
the engine program reading and writing JSON, and C# reading the results. "C# memory kept after"
is what the C# process still holds once the results are dropped (reusable buffers kept by .NET).

Engine 0.6.2, host 0.1.0, 4 cores
ping round trip: 68.5 µs average over 5000
one-bay frame linear3d round trip: 2592.0 µs average over 2000
  of which host parse 19 µs, engine solve 2271 µs, host write 36 µs

| model | nodes | elements | DOF | request | response | C# serialize | host parse | engine solve | host write | C# parse results | total | overhead | engine peak memory | pipe + framing | C# allocated per run | C# memory kept after |
|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 3×3 bays, 4 storeys | 80 | 160 | 480 | 47 KB | 164 KB | 0 ms | 0 ms | 9 ms | 0 ms | 1 ms | 12 ms | 2 ms (20%) | 10.9 MB | 1 ms | 91 KB | 492 KB |
| 6×6 bays, 8 storeys | 1,505 | 2,128 | 9,030 | 644 KB | 2.2 MB | 2 ms | 1 ms | 167 ms | 4 ms | 8 ms | 193 ms | 25 ms (13%) | 51.8 MB | 10 ms | 5.0 MB | 7.3 MB |
| 10×10 bays, 12 storeys | 5,665 | 8,184 | 33,990 | 2.4 MB | 8.4 MB | 6 ms | 5 ms | 1327 ms | 15 ms | 30 ms | 1420 ms | 94 ms (7%) | 191.3 MB | 37 ms | 12.9 MB | 31.3 MB |
| 12×12 bays, 16 storeys | 10,569 | 15,392 | 63,414 | 4.6 MB | 15.9 MB | 13 ms | 12 ms | 5515 ms | 32 ms | 95 ms | 5758 ms | 243 ms (4%) | 343.4 MB | 90 ms | 36.9 MB | 33.1 MB |
| 15×15 bays, 20 storeys | 20,096 | 29,440 | 120,576 | 8.9 MB | 30.4 MB | 29 ms | 36 ms | 22527 ms | 59 ms | 107 ms | 22902 ms | 375 ms (2%) | 874.5 MB | 144 ms | 71.4 MB | 46.2 MB |

C# process peak working set: 170.4 MB

| echo payload | round trip (median) | throughput |
|---|---|---|
| 1 KB | 0.08 ms | 26 MB/s both ways |
| 160 KB | 0.39 ms | 810 MB/s both ways |
| 2.0 MB | 5.72 ms | 699 MB/s both ways |
| 8.0 MB | 32.17 ms | 497 MB/s both ways |
| 64.0 MB | 260.66 ms | 491 MB/s both ways |

What this shows:

- Running the engine as a separate program costs 2% to 20% of the total, falling as models grow.
  The engine's solve is the rest.
- A round trip with no work costs about 20 to 70 µs, so many small analyses are cheap too.
- Solve time grows quickly with model size (34,000 DOF in 1.3 s, 120,000 DOF in 22.5 s, with
  875 MB in the engine process). Speeding up the engine's solver for big models is separate work.
- A 4-node frame takes about 2.2 ms inside the engine itself; that is the engine's fixed cost per
  analysis, not the transport.
