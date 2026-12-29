# Konstrui for Revit (add-in)

Works out the forces in the steel frame of a Revit model and checks every member, without leaving Revit.
Whatever Revit can do, Revit does: its own loads and combinations are used, its views show the diagrams, its
Results Explorer, schedules and tags hold the results that are stored. Konstrui's own 3D window is for what
Revit can't show: how the building moves and sways.

Everything is on one tab, **Konstrui**, in the order of the work. Modelling, supports, loads and combinations stay on
Revit's own **Analyze** tab, and nothing of them is repeated.

| Group | Buttons |
|---|---|
| **Analyse** | **Run Analysis** reads the frame, its loads and combinations, works out the forces and checks every member. **Analysis Settings** sets how |
| **Results** | **Bending Moment**, **Shear Force**, **Axial Force**, **Minor-Axis Bending**, **Deflection**, **Reactions** and **Storey Drift**, in the Revit view in front. Press again to take one off, or **Clear Results** |
| **Design** | **Utilisation**, **Design Status** (pass, warning, fail) and **Section Sizes** colour the members themselves |
| **Report** | **Store Results** writes the results into the project, for Results Explorer, schedules and tags |
| **Panels** | **Results** and **Member Detail** bring out Konstrui's two panes. **3D Viewer** opens its own 3D window |

These change the project, each as one step that Revit's Undo takes back: **Analysis Settings**, **Apply to Model**, **Store Results**,
**Add to Revit**, and the first drawing with **Value labels** or **Printable** in a file, which adds the looks for it (analysis display styles, which you can change).
Any change makes Revit forget what could be redone, so if there is something to redo that first one says so and waits for a second press.
Analysing leaves the file as it is, and so does every other drawing.

The analysis runs in a program of its own (`viewer\Konstrui.Viewer.exe`), which starts the engine as another.
Revit never waits for them, and goes on if one of them crashes: the pane then says what happened.

## The 3D window

A tab beside Revit's views. It shows the building from a Revit 3D view and the
analytical model, and moves the analytical model (mode shapes, deflections, time histories) on
the graphics card. It is drawn with Direct3D 11 through Vortice, on the best graphics card in the
computer (integrated graphics are fine), by a program of its own: orbiting and animating never wait for Revit, and
Revit never waits for the window.

- **Building:** everything the active 3D view shows (or the default `{3D}` view), with Revit's
  own colours and glass. Family types placed many times are stored once and drawn as copies.
  Linked models are included.
- **Analytical model** shows members and panel outlines joined at shared points.
- **Analyse** in it shows member utilisation, load-case deflections and natural modes for this project's frame.
  *Sway test* animates an artificial sway. *Engine modes* demonstrates a separate generated shell model.
- **Check card:** moves the analytical model on your card and checks every point against the same
  sum done on the processor.

## Analyse a frame

1. In Revit, create the analytical model with Analytical Automation or the analytical drawing tools.
   Review connectivity, sections, physical material assets, releases, panel openings, deck directions
   and boundary conditions. Linked buildings can appear in the view. Analysis covers the active file.
2. Press **Run Analysis** on the Konstrui tab. The pane beside Properties says whether every member passes and which one is
   critical. Its four lights say whether the model, the loads, the analysis and the design still hold. With no applied loads it reports self-weight only.
   (**Analyse** in the 3D window does the same check there, with moving pictures of it.)
3. Use **Loads**, **Combinations** and **Supports** to open Revit's own tools. To start a sample,
   review the proposed intensities and press **Add to Revit**. The proposal fills missing load categories
   and supplies combinations when none were read. It cannot detect gaps within a partially loaded category.
   Check the hosts and factors in Revit. Existing combinations may need to include new cases.
4. It analyses again after adding loads. The **Design** tab of the pane lists members by utilisation, all of them or one kind at a
   time. Grey means unchecked, amber is from the warning level to 100%, red is over it. Pick one to select it in Revit. Select one in
   Revit and the list goes to it. Keep the file active to make changes or select elements.
5. The **Results** tab has one box for the load: the governing combination of each member, the ULS envelope, every ULS and SLS
   combination and every load case. The arrows step through them and the drawing follows. ULS combinations have second-order effects,
   SLS combinations and load cases are first order. The list below shows what is drawn: members by force, reactions with the
   largest and smallest of any strength combination, or storeys with their drift and its limit. Deflection and drift
   go to a combination that suits them.
6. The drawing is not in the file: it is gone when the file closes. Bending is drawn on the tension side.

### On the screen and on paper

The graphics card draws the results inside Revit's own views: 3D views, plans, sections and elevations. Members have their real shape. In a view of the
real building they lie on the real members, in an analytical view on the analytical lines. A plan shows its own storey, a 3D view with a section box what
is in the box. The pane says what the colours are, and how many times movements are magnified.

- **Animate** moves the deflected shape or the storey drift there and back. You can zoom and pan while it moves.
- **Diagram scale** makes diagrams and movements larger or smaller.
- **Value labels** writes the 100 largest values. Text is Revit's, and the slow part.
- **Printable** has Revit draw with its own diagrams instead. Use it for sheets, print and PDF: the usual drawing shows on the screen and in exported pictures only.
  The analytical model has to be visible in the view.

4,475 members move at about 75 draws a second (1.2 million triangles, Revit 2025.4, on the computer it was written on).

### Change a section

**Member Detail**, below the views, has one member: its bending, shear and axial force along it (move the pointer along to read all three
at one place) and every check with demand, capacity and clause of EN 1993-1-1.

Its **Section** list has every size of the families in the project, with the utilisation each would give by the forces of the last analysis.
Sizes that are not loaded come from the type catalogues beside Revit's own families, and are loaded when applied.
**Apply to Model** changes the type of the real member and of its analytical member, **Apply to All** does so for every member of that kind with
the same section. The percentages are estimates, because stiffer members draw more force: run the analysis again to confirm.

### Analysis Settings

Saved in the project, so everyone who works on it has the same. Every setting there does something:

| Page | Settings |
|---|---|
| General | Joint merge tolerance, rigid floor diaphragms, stiffness of cracked concrete, and whether to run again by itself after a change |
| Second-order effects | P-Delta or first order, initial sway imperfection, iterations and tolerance |
| Dynamic analysis | Number of modes, share of live load in the mass |
| Design checks | Limits for live load deflection, total deflection and storey drift, restraint from slabs, warning level |

A frame that buckles before its loads are on is said to give way at once: the lean check that comes first shows it.

### After a change

An edit that changes the frame makes the results out of date: the pane says so and the diagram leaves the view.
**Run Analysis** again. Undo the edit and they are back at once, diagram included; redo it and they are out of date again.
Edits that don't touch the frame (a note, a door, a view) change nothing. In a file so big that reading its frame takes over
0.4 seconds twice in a row, any edit counts as a change, so that Revit doesn't wait after each one.

### Store results

**Store Results** writes them into the file, as one step to undo:

- **Results Explorer** (Revit's own, on the Analyze tab) draws forces, moments and movements for every load case, and adds them up for
  Revit's load combinations. They are linear results. The second-order effects that the checks take in are not in these.
  Close and open Results Explorer after storing new results: it remembers the ones it has read.
  Tick one kind of result there at a time, such as Moments My. Each kind takes Results Explorer a second or more to draw the first time in a view, and
  "Results for members" is nine of them on top of each other. It draws without values at the members, because Revit needs seconds
  to draw all that text at every zoom. With **Value labels** pressed in the pane, the next **Store Results** turns them on.
- The schedule **Konstrui - member checks** lists the members by utilisation, with the check and the combination that govern.
- The 3D view **Konstrui - utilisation** colours them. Its colours are view filters, so they can be used in any view.
- The schedule and the colours use four shared parameters on the **analytical** members (`Konstrui utilisation %` and three others), which can be tagged as well.
  Beams and columns themselves get none.

Stored results stay as they were until the next **Store Results**. They do not follow the model: look in the pane for whether they are
still true.

### Reading the checks

This is a preliminary steel frame check. Verify the design basis, local code and loading with the
responsible structural engineer before relying on the results. Konstrui does not certify the structure.

- Joints within 20 mm merge and level floors act as rigid diaphragms, unless set otherwise. Where no explicit point restraint
  applies, the solver can assume pinned column feet. Check transfer levels and support conditions.
- Movements use the stiffness that the material in Revit gives. Revit's US steel assets have about 200 GPa, Eurocode steel
  is 210 GPa: with the first, deflections come out 5% larger.
- A slab that Revit analyses as **two-way** gives each spot of its load to the nearest beam: triangles on the short sides of a bay, trapezoids on the long ones. Other slabs carry
  one way. For those the solver uses the associated deck direction when available,
  otherwise it estimates a direction from the framing. Suspect deck directions
  need review. The direction check compares maximum tributary widths in perpendicular directions
  and flags a ratio above 1.5. It never rotates the deck. Panels do not provide shell bending stiffness.
- Structural walls stand in the frame as wide columns, a storey at a time, fixed at the foot where nothing is below. Beams along their tops work as part of them, so
  columns at a wall's ends share its work. A wall with openings, or one that is not upright and rectangular, does not stiffen the frame yet, which the pane says: split it beside the openings.
- Concrete is taken at 50% of its uncracked stiffness, for cracking and creep. Analysis Settings has the value. Check the material: the C40 of Revit's UK template has 20.5 GPa, where
  EN 1992-1-1 has 35. Concrete is analysed, with all its forces, deflections and drift, but **not checked**: there is no reinforcement design.
- Member and slab self-weight are added automatically. A beam's weight includes the part inside the slab. Do not enter them twice. The first dead term
  in a combination supplies the self-weight factor, defaulting to 1. Revit material volumes can
  include the entire deck depth without deducting rib voids. Check the resulting mass.
- The proposed intensities are example inputs. Wind is a simplified pressure on exposed edges.
  With no readable combinations the solver uses its EN 1990 UK defaults. It checks strength with
  second-order effects and a sway imperfection of 1/200. Modal mass includes dead and 30% of floor live load. Both can be set.
- The preliminary EN 1993-1-1 checks assume hot-finished hollow sections, restraint from supported
  slabs and a nominal 100 mm seat beyond the column face for pinned beams. The live load deflection check
  uses span/360, or span/180 for a free end, and storey drift is checked against height/300. The largest total deflection is told, and checked when a limit is set.
  Review restraint and actual detailing. There is no connection design, foundation design or Class 4 section check.

See the [Revit workflow and implementation plan](WORKFLOW.md) for where each input and result belongs.

## Install (Windows)

Needs the .NET 8 SDK. Build the Rust engine for **Run Analysis** and **Engine modes**.

1. Close Revit.
2. From the repository root, build the engine.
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

## Using the 3D window

Open a model and a 3D view, then press **3D Viewer** on the Konstrui tab.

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
dotnet test clients\dotnet\tests\Konstrui.Analysis.Tests -c Release
dotnet test clients\dotnet\tests\Konstrui.Viewer.Tests -c Release
```

Build the engine first to include the solver-backed tests. The last set starts the window's program and breaks it on purpose (windows will flash by), using the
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

1. An empty project with a few walls: press **3D Viewer**. The walls show in their colours.
2. One of your real projects in a 3D view: note the time in the status bar after "Read in", the
   triangles, the frames per second and the graphics memory, and whether the right card is named.
3. **Results → Sway test**, then **Colour by movement** and **See through**.
4. **Check card**: it should say "Card check passed".
5. Change something in Revit, then **Reload from Revit**.
6. Orbit while Revit is busy (for example while it opens another view): the window keeps moving.
