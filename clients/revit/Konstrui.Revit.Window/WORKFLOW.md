# Structural analysis inside Revit

Keep the project in Revit. An engineer should be able to change a load once, press **Run Analysis**, pick
the governing member and inspect its Revit properties. Revit owns the inputs, the project history, the
diagrams, the stored results and the drawings. Konstrui owns the computation, the pane that says what came out, and
a 3D window for what Revit can't show.

## What belongs where

| Engineering task | Revit already provides | Konstrui today | Next integration |
|---|---|---|---|
| Define the structure | [Analytical members and panels](https://help.autodesk.com/cloudhelp/2025/ENU/Revit-StructEng/files/GUID-2A0652F2-2AC1-4009-9AD4-ADF41E0048D2.htm), openings, links and physical associations | Reads members, sections, materials, releases and panel outlines. Models the frame and distributes panel loads. | Audit connectivity before solving. Select the offending ends and flag unsupported links and offsets. |
| Keep geometry coordinated | [Analytical Automation](https://help.autodesk.com/cloudhelp/2025/ENU/Revit-HaveYouTried/files/GUID-5C8E93DF-87C1-4378-A497-6355401B7002.htm), element types and material assets | Uses the active document and selects the associated physical member when possible. | Offer Revit's automation command for missing geometry. Detect physical changes that require analytical updates. |
| Define supports | Point, line and area boundary conditions, restraints and springs | Reads point restraints, reports limitations and can infer pinned feet. **Supports** opens the native command. | Preview inferred supports. Require review before publishing results. Add spring and distributed support models with benchmark cases. |
| Apply actions | Hosted point, line and area loads, cases, natures, orientations and display settings | Reads native loads. **Add to Revit** can create missing example actions on analytical hosts, as one step to undo. | Preview proposed hosts, magnitudes and totals by level. Support project-specific wind and occupancy rules. |
| Combine actions | [Cases, combinations, envelopes and limit states](https://help.autodesk.com/cloudhelp/2025/ENU/Revit-StructEng/files/GUID-83CC4548-F220-4C5B-A50B-82D42CE03460.htm) | Uses readable combinations. Generates a starting set if absent. Flags loaded cases absent from strength combinations. | Preserve envelope membership, validate nested factors and support each version's serviceability states. Require the engineer's choice of national annex. |
| Inspect behaviour | Selection, properties, view filters and [Results Explorer](https://help.autodesk.com/cloudhelp/2027/ENU/Revit-StructEng/files/GUID-6306DBB0-C496-4C97-8D7F-56B33A356214.htm) | The pane lists every member, and selecting goes both ways. **Show** draws utilisation, moments, shear, axial force and movement in the Revit view in front. **Store Results** fills Results Explorer. The 3D window shows sway and modes. | Reactions in the results package. Values at the cursor. |
| Detail and document | Member end forces, tags, schedules, connection tools and shared parameters | **Store Results** writes utilisation, governing check and combination to the analytical members, a schedule of them and a coloured 3D view. | Offer approved end forces for detailing. Add the run date and a stale mark to what is kept. A calculation report. |

## A change from start to finish

1. The engineer changes the live load in Revit. Konstrui reads the frame again when Revit is free and compares it with the one it
   analysed. If it differs the pane says "Out of date" and the diagram leaves the view. An edit that leaves the frame alone changes nothing.
2. **Run Analysis** reads a fresh frame and gives it to a program of its own, which runs the solver as another. Revit goes on meanwhile.
   The pane shows missing inputs, assumptions and unsupported features with the member list.
3. The engineer picks the governing member. Revit selects the physical element where linked, otherwise
   the analytical member. Change its type or releases in Revit, coordinate the analytical model and rerun.
   Undo the change instead, and the earlier results and their diagram are back at once: results are filed by the frame they came from.
4. If adding proposed loads, review the input values first. Revit commits the changes in one transaction,
   then Konstrui reads what Revit actually stored. Revit Undo reverses the addition.

## Delivery sequence

**1. Built: analyse, inspect, show and keep.** Keep the [first-check limitations](README.md#reading-the-first-check)
visible. A write must target only the originating active document.

**2. Built: a tab of its own, and the design loop.** The ribbon in the order of the work, one box for every load, lights for what still holds,
Analysis Settings saved in the project. Member Detail with every check and its clause, every size in Revit's catalogues with an estimate, Apply to Model, reactions
and storey drift.

**3. Built: fast drawing in Revit's views.** Members in their real shape, coloured by utilisation, status or section; diagrams, arrows, the deflected shape and storey
drift, still or moving. Drawn on the graphics card from inside Revit (DirectContext3D), with no transaction. It does not print, so **Printable** keeps Revit's own diagrams for sheets.

**Built with it: the analysis of concrete buildings.** Walls stiffen the frame, two-way slabs carry both ways, cracked concrete has less stiffness. Tried on a building of 20 storeys with
a core. What lacks is the design: reinforcement of beams, columns and walls to EN 1992-1-1, walls with openings, flat slabs without beams.

**4. Next: simulations.** Natural modes, buckling modes, column removal, key elements, load paths, support settlement and wind from any side come first: the
engine has what they need. After them the response spectrum, time history, blast and impact, construction stages and fire, then pushover and collapse.

**5. Report and detailing.** Sheets and a calculation report. Let engineers choose which combination populates member end
forces. Show a preview before changing existing data. Mark stored results as stale after a change, including one in a linked file.

**6. Plug-ins, for specialised work.** Everyday analysis and checks stay on the built-in engine. A plug-in brings another engine and its own buttons, and nothing of it
shows until it is added. OpenSeesPy, for severe earthquakes and a second answer, comes as the user's own download, because redistributing it commercially needs a licence.
ETABS and SAP2000 run through the user's own licensed copy. OpenCourant, for members that break, debris and demolition, is a download as well and still has to be tried.
The analysis contract covers linear, P-Delta, modal and buckling; the rest needs its second version (steps, hinges, removed members). Load combinations come from Revit, for every engine.

## What Revit does with results (measured in Revit 2025.4)

- **Results Builder** (`Autodesk.ResultsBuilder.DBApplication`) is the store behind Results Explorer. The Explorer shows a package only if it
  has the type `Static`, units `Metric` (m, N, Nm, rad), positions along the member in metres (`DomainResultType.X`), and names for the vendor, provider and model.
- Results are filed under load cases. The Explorer adds them up for Revit's combinations. So only linear results belong in it.
- Update a package in place. Deleting one while the Explorer is open makes it show errors that hold Revit up. It
  reads a package once: close and open it to see newer results.
- The Explorer is slow with text. With the values of all nine kinds of result written at 275 members, one redraw took 1.5 to 1.9 s in a test. In real use,
  full screen, redraws of up to 34 s were logged. Without the text it takes 0.1 s or less. It draws with the styles `Diagram forces`, `Diagram moments` and `Diagram displacements`,
  makes them if they are missing and leaves existing ones alone, so **Store Results** puts them there without text.
- The first time in a view it also takes 1 to 1.5 s for each kind of result. Storing fewer points, or zeros, makes no difference. Leaving out results
  makes it show an error.
- An updated package keeps what the update says nothing about. Results of a load case without loads must be written over with zeros.
- The API reference assembly does not include it, so Konstrui finds it by reflection and goes without when it is missing.
- Diagrams use the Analysis Visualization Framework. Drawing and clearing them needs no transaction: no step in the undo list, and no change to the file.
  Creating its display style does need one, and a transaction after an undo empties the redo list. So a diagram that comes back by itself never creates a style.
  Revit renews the legend only in a transaction. One that is rolled back, after `Regenerate`, does it, takes 0.02 s and leaves the undo and redo lists as they were.
- A dockable pane can be registered only while no file is open.
- DirectContext3D draws in 3D views (in perspective as well), plans, sections and elevations. It needs no transaction, shows in exported pictures and not in print or PDF, and has no text.
  It is not cut by a plan's view range or a section box, so what to leave out is worked out before. A million triangles take seconds to load when each is given as an object, and little when
  the index buffer is written as plain 16-bit numbers.
- A real beam hangs under its analytical line, by the slab and half its depth. Where is measured on the family's own geometry, once for all of a type that are justified alike.
- A pane docked below the views gets no height, whatever minimum it asks for. Its place is an AvalonDock group, whose `DockHeight` can be set. Panes at the sides are given the width they ask for.
- The first reading of a frame in a fresh Revit takes several times longer than the next (0.48 s, then 0.06 s for 275 members). One slow reading says nothing about the size of a file.
- `Document.LoadFamilySymbol` takes one size out of a family in the library into a project that has the family. What each column of the type catalogue beside it holds is found by comparing it with a size that is loaded.

## Compared with Tekla Structural Designer

The same frames, loads and combinations in Tekla Structural Designer 26.1 and in Konstrui, both with E = 210 GPa and braces that can't twist:

| | Tekla | Konstrui |
|---|---|---|
| Five storeys, 275 members: hardest column, linear | 1,193.9 kN | 1,193.9 kN |
| Beam moment | 111.34 kNm | 111.34 kNm |
| Beam sag | 14.04 mm | 14.07 mm |
| 20 storeys, 3,400 members: wind column, linear | 5,270.7 kN | 5,270.7 kN |
| Brace | 1,150.6 kN | 1,150.7 kN |
| 20 storeys, second order, column under wind and live load | 16,797 kN | 16,798 kN |

Small differences that remain: column moments of a few kNm differ by up to 1.4% (linear) and 3% (second order). Within a column between two floors, Tekla's
second-order moment includes the bow between its ends. Konstrui leaves that to the buckling check.

Tekla's own EN 1993 design of the five-storey frame, under two combinations:

| Hardest | Tekla | Konstrui |
|---|---|---|
| Floor beam 356x171x51, bending | 0.830 (263.9 of 318.1 kNm) | 0.830 |
| Main beam 457x191x67 | 0.816, bending | 0.825, side buckling between the cross-beams |
| Column 254x254x107 | 0.925 | 0.949 |
| Column 254x254x73 | 0.705 | 0.735 |
| Brace CHS 193.7x12.5 | 0.453 | 0.507 |

Where they differ Konstrui is on the safe side. Tekla also limits the total sag, to 1/200 of the span unless told otherwise. The UK National Annex
suggests limits for the live part only, which is what Konstrui checks. The floor beams of the sample sag 1/180 in all, so the pane names the beam
that sags most, for the engineer to judge.

**Signs.** In the built-in engine's member forces, `Vy` has the opposite sign to the slope of `Mz`. Konstrui turns it round when it makes a
diagram. An adapter for another engine must follow the contract, not copy the raw values.

## Decisions before design use

- Which design standard, national annex, occupancy and wind basis govern this project?
- Which inferred supports, diaphragms, deck weights and restraint assumptions has the engineer accepted?
- Who can publish an approved result package, and which revisions should remain available?

The five-storey example illustrates why review matters. Revit reported 4.981 kN/m² for the slab
where the original hand calculation used 3.5. Its five decks also ran parallel to the secondary
beams. The revised sample spans across them and retains Revit's reported mass. With the example
loads and 19 combinations, C-B4-1 reached 94.92% utilisation. This is a regression example for
the software, with no project-specific design approval.
