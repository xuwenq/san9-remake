using Godot;
using System.Diagnostics;

namespace San9.Client.Godot;

/// <summary>Debug-only evidence for input routing and modal timing around personnel workflows.</summary>
internal static class PersonnelInputTrace
{
    private static ulong _inputSequence;
    internal static bool IsPersonnel(Control? control) =>
        control is TraineeWindow or TraineeSpeechView or TraineeTacticSceneView;

    internal static bool IsRelevant(InputEvent input) =>
        input is InputEventMouseButton { ButtonIndex: MouseButton.Left or MouseButton.Right } ||
        input is InputEventKey { Echo: false, Keycode: Key.Enter or Key.KpEnter or Key.Space or Key.Escape };

    internal static string Describe(Node? node) => GodotObject.IsInstanceValid(node)
        ? $"{node!.GetType().Name}:{node.Name}#{node.GetInstanceId()}" : "-";

    [Conditional("DEBUG")]
    internal static void Log(string stage, Node? view, string? detail = null) =>
        GD.Print($"PERSONNEL_INPUT tick={Time.GetTicksMsec()} frame={Engine.GetProcessFrames()} input={_inputSequence} {stage} view={Describe(view)} {detail}");

    [Conditional("DEBUG")]
    internal static void WindowInput(Node? view, InputEvent input, string detail)
    {
        _inputSequence++;
        Input("window", view, input, detail);
    }

    [Conditional("DEBUG")]
    internal static void Input(string stage, Node? view, InputEvent input, string? detail = null)
    {
        if (!IsRelevant(input)) return;
        string action = input is InputEventMouseButton mouse
            ? $"{mouse.ButtonIndex}/{(mouse.Pressed ? "down" : "up")} pos={mouse.Position} double={mouse.DoubleClick}"
            : $"{((InputEventKey)input).Keycode}/{(input.IsPressed() ? "down" : "up")}";
        Log(stage, view, $"{action} {detail}");
    }
}
