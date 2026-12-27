# Konstrui display test (Revit add-in)

A small Revit 2025+ add-in that draws Konstrui meshes, deflected shapes and mode-shape
animations in normal Revit views through DirectContext3D, and times how fast that is. It is a
test tool, not the finished feature: the numbers it saves decide how the real display fills its
graphics buffers, and confirm or move the speed targets in the display plan.

The drawing is temporary graphics, not Revit elements: nothing is added to the model or saved,
and it disappears when you press **Clear** or close Revit.

## Install (Windows)

Needs the .NET 8 SDK, and Rust if you want the **Engine modes** button.

1. Close Revit.
2. From the repository root, build the engine (optional, for **Engine modes**):
   ```
   cargo build --release -p konstrui-engine-host
   ```
3. Build and install the add-in:
   ```
   powershell -ExecutionPolicy Bypass -File clients\revit\Konstrui.Revit.DisplayBench\install.ps1
   ```
   Add `-RevitYear 2026` for Revit 2026.
4. Start Revit. The first time, Revit asks whether to load "Konstrui display test": choose
   **Load once** or **Always load**.

To remove it, delete `Konstrui.DisplayBench.addin` and the `Konstrui.DisplayBench` folder from
`%APPDATA%\Autodesk\Revit\Addins\2025`.

## Buttons (Konstrui tab, Display test panel)

| Button | What it does |
|---|---|
| Show mesh | Draws a generated slab-and-column building (20,000 to 5,000,000 triangles), bent by a sway shape and coloured in 12 bands by how far each point moves. |
| Animate | Starts or stops the sway animation on the mesh that is showing (or on a 20,000-triangle building). |
| Engine modes | Runs Konstrui's engine (modal analysis, 6 modes) on a 3 × 3-bay, 5-storey building and animates the mode you pick. |
| Speed test | Times every mesh size in every buffer method in the active view and saves the results. |
| Clear | Removes the drawing and stops any animation or speed test. |

## Watching the live frame rate

While something animates (**Animate**, **Engine modes** or **Speed test**), the add-in writes the
frame rate about once a second to `Documents\Konstrui\live-fps.log`. To see it in a terminal:

```
powershell -ExecutionPolicy Bypass -File clients\revit\Konstrui.Revit.DisplayBench\watch-fps.ps1
```

## Running the speed test

1. Open a project (an empty one first, then one of your real projects) and a 3D view.
2. Press **Speed test** and choose 5,000,000 triangles only, or all sizes. Leave Revit alone until the results dialog appears: moving
   the view or switching windows changes the numbers. It takes a few minutes; a slow case stops
   after 8 seconds.
3. The results are in `Documents\Konstrui`:
   - `display-speed-test-<time>.csv`: one row per mesh size and method.
   - `display-speed-test-<time>-frames.csv`: every measured frame.
   - `display-speed-test-<time>-about.txt`: Revit version, Windows, and how Revit lays out
     vertex memory.

Send those three files back, with your graphics card's model (Task Manager → Performance → GPU).

### What it measures

Each case shows the animated building and, after 10 warm-up frames, times up to 180 frames:

- **screen_fps**: screen updates per second, the real frame rate. The results dialog and the live
  log show this one.
- **draw_fps** and **interval**: from the middle gap between draw calls. Revit usually draws twice,
  close together, per screen update, so this reads higher than what you see. (Files saved before
  this column was added call it `fps` and have no `screen_fps`.)
- **render**: time inside Konstrui's drawing code per frame.
- **fill**: part of render spent writing the moving mesh into graphics buffers.
- **upload**: time to build all buffers the first time (the first-draw target).
- **private_mb / managed_mb**: Revit's memory after the case.
- **views**: which kinds of view Revit asked Konstrui to draw.

The six buffer methods:

| Method | Every frame |
|---|---|
| Static | Nothing is rewritten; Revit only redraws. This is Revit's own cost. |
| StreamRefill | Positions and colours rewritten through Revit's per-vertex objects. |
| RawRefill | The same, written straight into the buffer memory. |
| StreamRefillShaded / RawRefillShaded | As above, plus normals for lit faces. |
| Preuploaded | Up to 24 frames built once (within 768 MB); each frame only picks one. |

The two Stream methods are left out above 1,000,000 triangles: they take about 0.5 s per draw at
500,000 and grow in step with the mesh.

Raw writing first checks how Revit lays out one vertex in memory by writing a known vertex and
reading it back. If the layout isn't recognised, raw cases fall back to Revit's objects and say
so in the notes column.

### Targets (from the display plan)

| Measure | Target | Lowest acceptable |
|---|---|---|
| First draw, 20,000 nodes (about the 20,000 to 100,000-triangle cases) | 0.5 s | 1 s |
| Animation, 20,000 nodes, empty project | 30 fps | 15 fps |
| Animation, 20,000 nodes, real project | 24 fps | 10 fps |
| Animation, 100,000 nodes (about the 100,000 to 500,000-triangle cases) | 15 fps | 5 fps |

### Checks by hand

The speed test runs in the active view only. With **Show mesh** (20,000 triangles), please also
look at, and note:

1. A plan view and a section: does the mesh appear?
2. A 3D view with a section box: is the mesh cut by the box?
3. Print or export a 3D view to PDF: does the mesh appear?
4. Orbit and zoom while **Animate** runs: any lag you can see?

Not in this test yet: the comparison with Revit's Analysis Visualization Framework.

## Building on Linux or macOS

The project compiles anywhere (`EnableWindowsTargeting`), for checking changes:

```
dotnet build clients/revit/Konstrui.Revit.sln
```

It only runs inside Revit on Windows. The Revit-free parts it uses (mesh, chunking, colours,
animation, raw vertex writing, the test plan) live in `clients/dotnet/src/Konstrui.Display` and
are tested by `clients/dotnet/tests/Konstrui.Display.Tests`.
