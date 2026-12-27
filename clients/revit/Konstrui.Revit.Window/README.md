# Konstrui 3D window (Revit add-in)

Konstrui's own 3D window beside Revit. It shows the building from a Revit 3D view and the
analytical model, and moves the analytical model (mode shapes, deflections, time histories) on
the graphics card. It is drawn with Direct3D 11 through Vortice, on the most powerful graphics
card in the computer, on a thread of its own: orbiting and animating never wait for Revit, and
Revit never waits for the window.

Nothing is added to the Revit model or saved.

## What it does today

- **Building:** everything the active 3D view shows (or the default `{3D}` view), with Revit's
  own colours and glass. Family types placed many times are stored once and drawn as copies.
  Linked models are included.
- **Analytical model:** analytical members, and analytical panels as outlines (there is no mesher
  yet), joined at shared points.
- **Results:** *Sway test* is a made-up sideways sway on your own analytical model, to check the
  movement and colours. *Engine modes* runs Konstrui's engine for the mode shapes of a generated
  test building (Revit models go to the engine once there is a mesher).
- **Check card:** moves the analytical model on your card and checks every point against the same
  sum done on the processor.

## Install (Windows)

Needs the .NET 8 SDK, and Rust if you want **Engine modes**.

1. Close Revit.
2. From the repository root, build the engine (optional, for **Engine modes**):
   ```
   cargo build --release -p konstrui-engine-host
   ```
3. Build and install the add-in:
   ```
   powershell -ExecutionPolicy Bypass -File clients\revit\Konstrui.Revit.Window\install.ps1
   ```
   Add `-RevitYear 2026` for Revit 2026.
4. Start Revit. The first time, Revit asks whether to load "Konstrui 3D window": choose
   **Load once** or **Always load**.

To remove it, delete `Konstrui.Window.addin` and the `Konstrui.Window` folder from
`%APPDATA%\Autodesk\Revit\Addins\2025`.

## Using it

Open a model and a 3D view, then press **3D window** on the Konstrui tab.

| Control | What it does |
|---|---|
| Left drag | Orbit |
| Right or middle drag, or Shift + left drag | Pan |
| Wheel | Zoom towards the pointer |
| F | Fit the whole model |
| Space | Play or pause the movement |
| Reload from Revit | Reads the 3D view and analytical model again (after you change the model or the view) |
| Building, Analytical | Show or hide each |
| See through | Makes the building see-through so the analytical model shows inside it |
| Results, shape, Scale | Pick what moves, which mode, and how much it is exaggerated |
| Colour by movement | Colours the analytical model by how far each point moves |

The status bar shows the graphics card in use, frames per second, triangles and lines, and how
much graphics memory the window uses.

To use a particular card, set the environment variable `KONSTRUI_GPU` to part of its name (for
example `NVIDIA`) before starting Revit.

## Testing on Windows

From the repository root:

```
dotnet test clients\dotnet\tests\Konstrui.Scene.Tests -c Release
dotnet test clients\dotnet\tests\Konstrui.Render.Tests -c Release
```

The second set draws on WARP (Windows' software renderer) and reads the pixels back. To run it on
your own graphics card instead, set `KONSTRUI_TEST_GPU=1` first:

```
set KONSTRUI_TEST_GPU=1
dotnet test clients\dotnet\tests\Konstrui.Render.Tests -c Release --logger "console;verbosity=normal"
```

In Revit, please try:

1. An empty project with a few walls: press **3D window**. The walls show in their colours.
2. One of your real projects in a 3D view: note the time in the status bar after "Read in", the
   triangles, the frames per second and the graphics memory, and whether the right card is named.
3. **Results → Sway test**, then **Colour by movement** and **See through**.
4. **Check card**: it should say "Card check passed".
5. Change something in Revit, then **Reload from Revit**.
6. Orbit while Revit is busy (for example while it opens another view): the window keeps moving.
