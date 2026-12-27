using Konstrui.Display;
using Konstrui.Scene;

namespace Konstrui.Revit.Window;

/// <summary>What one read of the Revit model gave: plain arrays, safe to hand to the window's thread.</summary>
internal sealed record Snapshot(string Title, SceneModel Scene, DisplayMesh Analytical, TimeSpan Took, string Notes);
