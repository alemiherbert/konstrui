# Konstrui 3D window (Revit add-in)

Konstrui's own 3D window, as a tab beside Revit's views. It shows the building from a Revit 3D view and the
analytical model, and moves the analytical model (mode shapes, deflections, time histories) on
the graphics card. It is drawn with Direct3D 11 through Vortice, on the best graphics card in the
computer (integrated graphics are fine), by a program of its own: orbiting and animating never wait for Revit, and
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

It opens looking the way Revit's 3D view does, in parallel projection or perspective as that view is.
The mouse works as in Revit's 3D views:

| Control | What it does |
|---|---|
| Middle drag | Pan |
| Shift + middle drag | Orbit, about the centre of the model |
| Wheel | Zoom towards the pointer |
| Double click with the wheel, or F | Show the whole model |

The left button does nothing outside the view cube: in Revit it selects, and there is nothing to select
here yet. As a tab, the window has Revit's scroll bars too: they move the view, and their thumbs go back
to the middle when it is moved some other way.

### The view cube

It looks and works like Revit's: sizes, colours and speeds were measured from Revit 2025's own cube.

| Part | What it does |
|---|---|
| Face, edge or corner | Click to look from there, zooming out or in to all of the model. Drag to orbit |
| Compass | Shows true north. Click a letter to look from that side, drag the ring to turn level |
| House | Back to the first view (or the one set as home) |
| Arrows around a face | Go to the face next to it |
| Curved arrows | Turn the picture a quarter |
| Small arrow below, or a right click | Revit's menu: home (also the Home key), perspective or orthographic, the front, the compass, and turning to one of the file's views or to a direction |

As in Revit, "all of the model" includes the levels that show in Revit's 3D view, though they are not drawn here:
hide them in that view and press **Reload** to have the building fill the window.

The place nearest to the present view is tinted. The cube is half clear until the mouse comes near.
**Save View**, **Lock to Selection**, **Orient to a Plane** and **Options** are greyed out for now.

| Button | What it does |
|---|---|
| Separate window / Tab in Revit | Moves it out of Revit's view tabs, or back |
| Reload from Revit | Reads the 3D view and analytical model again (after you change the model or the view) |
| Building, Analytical | Show or hide each |
| See through | Makes the building see-through so the analytical model shows inside it |
| Results, shape, Scale | Pick what moves, which mode, and how much it is exaggerated |
| Colour by movement | Colours the analytical model by how far each point moves |
| Space (key) | Play or pause the movement |

The status bar shows the graphics card in use, frames per second, triangles and lines, and how
much graphics memory the window uses.

### A tab beside Revit's views

The window opens as a tab among Revit's views. It can be clicked, dragged, floated and closed like
one, and takes Revit's background colour and light or dark theme. It is still Konstrui's own window
inside: Revit's commands, Project Browser and properties go on working with the last Revit view.
With **Tile Views** it takes a tile of its own, and with **Tab Views** it goes back among the tabs.

Revit's shortcuts for its windows work while the 3D window has the keyboard, also when you changed them
in Revit:

| Keys | What they do |
|---|---|
| WT, TW | **Tile Views**, **Tab Views** |
| None, unless you gave it one | **Close Inactive Views** |
| Ctrl + Tab, Ctrl + Shift + Tab | Go to the next view, or the one before |
| Ctrl + F4 | Close the tab |

Revit's other shortcuts do nothing there: they would act on a Revit view you are not looking at.

Autodesk has no official way to add a tab there (its dockable panes can't join the view tabs), so
Konstrui adds an ordinary document to the docking library Revit uses. When that isn't possible it
opens as a separate window and says why. If Revit ends within seconds of Konstrui changing the
tabs, the next one opens as a separate window, once.

### Several files, several Revits

Each open Revit file has a 3D window of its own, as it has views of its own: press **3D window** with
that file in front. As on Revit's own tabs, resting the mouse on the tab says which file it shows.
**Reload** reads that file, even when another is in front, and the window closes with its file.
Each window is a program of its own and takes 200 to 400 MB. Several Revits can be open at once, each
with its own windows.

While Revit is busy the tab keeps animating, but the mouse may wait for Revit. As a separate window
it never waits.

### When the window goes wrong

The window is a program of its own (`viewer\Konstrui.Viewer.exe`), started by the add-in and shown
inside the tab, so what goes wrong in it stays there:

- **It crashes** (a graphics driver fault, running out of memory): Revit goes on. The tab says what
  happened and offers **Open again**. After two crashes on one graphics card, the next card is used.
- **It freezes:** it is ended after about 10 seconds. While it is frozen, Windows can make Revit wait
  for it when a dialog opens or a window is minimised; then it is ended after about 5.
- **Revit ends,** normally or not: the window's program ends with it.

What happened is written to `%LOCALAPPDATA%\Konstrui\3d-window.log`. Reading the model still happens
inside Revit, because Revit allows it nowhere else.

### Graphics cards

Any card or integrated graphics that supports Direct3D 11 works. The window tries them in this order:

1. The dedicated card, if there is one.
2. Integrated graphics. They work in the computer's own memory, so the window lets itself use a
   quarter of what Windows shares with graphics (256 MB to 4 GB).
3. Windows' software renderer, on a computer with no usable card. It is slow on big models, draws
   without smoothing, and rests between frames so Revit keeps about half the processor.

If a card won't start, or stops responding more than three times, the window moves on to the next one.

To use a particular card, set the environment variable `KONSTRUI_GPU` to part of its name (for
example `NVIDIA`) before starting Revit.

## Testing on Windows

From the repository root:

```
dotnet test clients\dotnet\tests\Konstrui.Scene.Tests -c Release
dotnet test clients\dotnet\tests\Konstrui.Render.Tests -c Release
dotnet test clients\dotnet\tests\Konstrui.Viewer.Tests -c Release
```

The last set starts the window's program and breaks it on purpose (windows will flash by), using the
test hooks that `KONSTRUI_VIEWER_TEST_HOOKS=1` turns on. The second set draws on WARP (Windows' software renderer) and reads the pixels back. To run it on
your own graphics card instead, set `KONSTRUI_TEST_GPU=1` first:

```
set KONSTRUI_TEST_GPU=1
dotnet test clients\dotnet\tests\Konstrui.Render.Tests -c Release --logger "console;verbosity=normal"
```

`1` means the best card. Use part of a card's name, such as `Intel`, to test that one.

### Memory

`Konstrui.Viewer.Tests` also looks for leaks: it uses, opens, closes and crashes the window over and
over and checks that memory, handles, threads, window objects and graphics objects do not keep growing.
It makes one leak of each kind on purpose, to prove that it would notice. GitHub runs it on every push.

To watch a real Revit while you work:

```
powershell -ExecutionPolicy Bypass -File clients\revit\Konstrui.Revit.Window\watch-memory.ps1
```

It prints a line every 5 seconds for Revit and for the 3D window, says when something has kept growing
for 10 minutes, and keeps the numbers in `%LOCALAPPDATA%\Konstrui\memory`. It only reads. Press **S** for
a snapshot of what .NET holds in the 3D window (press it again later to see what has grown) and **Q** to
finish. `-Minutes 60 -Snapshots` does it all on its own. Snapshots need a small free tool, once:

```
dotnet tool install --global dotnet-gcdump
```

The `.gcdump` files also open in PerfView and Visual Studio. An NVIDIA card's driver can borrow a few
hundred megabytes while the window is kept busy, and gives them back seconds after it rests: that is
not a leak.

In Revit, please try:

1. An empty project with a few walls: press **3D window**. The walls show in their colours.
2. One of your real projects in a 3D view: note the time in the status bar after "Read in", the
   triangles, the frames per second and the graphics memory, and whether the right card is named.
3. **Results → Sway test**, then **Colour by movement** and **See through**.
4. **Check card**: it should say "Card check passed".
5. Change something in Revit, then **Reload from Revit**.
6. Orbit while Revit is busy (for example while it opens another view): the window keeps moving.
