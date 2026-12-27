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

It also says when a mesh is loading and how long that took.

## Running the speed test

1. Open a project (an empty one first, then one of your real projects) and a 3D view.
2. Press **Speed test** and choose 5,000,000 triangles only, or all sizes. Leave Revit alone until the results dialog appears: moving
   the view or switching windows changes the numbers. It takes a few minutes; a slow case stops
   after 8 seconds.
3. The results are in `Documents\Konstrui`, saved after every case, so a run you stop early keeps
   what it measured:
   - `display-speed-test-<time>.csv`: one row per mesh size and method.
   - `display-speed-test-<time>-frames.csv`: every measured frame.
   - `display-speed-test-<time>-about.txt`: Revit version, Windows, the graphics card and its
     memory, and how Revit lays out vertex and index memory.

Send those three files back. The graphics card is now named in the about file; if it says
"graphics card not found", add its model too (Task Manager → Performance → GPU).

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
- **preupload_frames**: frames stored by the pre-made methods.
- **moved_whole_pct**: share of vertices drawn from one copy that the graphics card moves (lean methods).
- **private_mb / managed_mb**: Revit's memory after the case.
- **views**: which kinds of view Revit asked Konstrui to draw.

The buffer methods:

| Method | Every frame |
|---|---|
| Static | Nothing is rewritten; Revit only redraws. This is Revit's own cost. |
| StreamRefill | Positions and colours rewritten through Revit's per-vertex objects. |
| RawRefill | The same, written straight into the buffer memory. |
| StreamRefillShaded / RawRefillShaded | As above, plus normals for lit faces. |
| Preuploaded | Up to 24 frames built once (within the memory budget); each frame only picks one. |
| RawRefillParallel | As RawRefill, with the movement worked out by SIMD and written by every processor core. |
| RefillLean | Parts that move as a whole are stored once and moved by the graphics card; only deforming parts are rewritten, as RawRefillParallel. |
| PreuploadedLean | As Preuploaded, but a 24-frame loop stores 13 frames (frame i and frame 12 − i look the same), and parts that move as a whole are stored once and moved by the graphics card. |

The two lean methods run twice per size. With the plain **Sway**, every floor moves as a rigid
plate: the best case, where almost nothing is rewritten or stored per frame. With **SwayAndSag**,
every slab also sags between its columns, so nearly every vertex moves differently: the worst
case. A real model sits between the two. A part counts as moving whole when its nodes move alike
to within 0.1% of the largest movement, which is less than a pixel on a whole-building view;
groups of fewer than 1,024 triangles or lines are not worth their own draw and are rewritten instead.

The memory budget for pre-made frames is a quarter of the graphics card's own memory, between
256 MB and 3 GB (768 MB when the card can't be read). It's shown before the test starts and in
the about file. At 5 million triangles one frame of the SwayAndSag case is about 77 MB, so the 13
stored frames need about 1 GB.

The two Stream methods are left out above 1,000,000 triangles: they take about 0.5 s per draw at
500,000 and grow in step with the mesh.

Raw writing first checks how Revit lays out one vertex in memory by writing a known vertex and
reading it back. If the layout isn't recognised, raw cases fall back to Revit's objects and say
so in the notes column. Index buffers are checked the same way and, when they're plain 16-bit
indices, written in one pass, which shortens the first draw in every method.

The parallel methods map every buffer they write, write them all at once on every core, then
unmap them. If Revit refuses to map several buffers at once, they write one at a time and say so
in the notes column.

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
