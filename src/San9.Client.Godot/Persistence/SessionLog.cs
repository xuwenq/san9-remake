using System.Text;
using San9.Core.Simulation;

namespace San9.Client.Godot;

// Diagnostics are local to the client; no command payloads, save contents or RNG state.
internal sealed class SessionLog(string root, long limit = 2 * 1024 * 1024)
{
    internal static SessionLog? Current { get; set; }
    internal string FilePath { get; } = Path.Combine(root, "logs", "game.log");
    private readonly object _gate = new();
    private string? _failure;

    internal void Write(string message)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                var file = new FileInfo(FilePath);
                if (file.Exists && file.Length >= limit) File.Move(FilePath, FilePath + ".1", true);
                File.AppendAllText(FilePath, $"{DateTimeOffset.Now:O} {message}\n", Encoding.UTF8);
                _failure = null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            { _failure = e.Message; }
        }
    }

    internal string Export(string state)
    {
        lock (_gate)
        {
            Write("diagnostic " + state);
            if (_failure is not null) throw new IOException(_failure);
            string path = Path.Combine(Path.GetDirectoryName(FilePath)!, "diagnostic.txt");
            File.WriteAllLines(path, new[] { FilePath + ".1", FilePath }.Where(File.Exists)
                .SelectMany(file => File.ReadLines(file)).TakeLast(500), Encoding.UTF8);
            return path;
        }
    }

    internal static string Describe(SimulationState state) =>
        $"boundary={state.Boundary} control={state.ActiveControl} childDecisions=" +
        string.Join(",", KinshipXun.PendingDecisions(state).Select(c =>
            $"{c.Id}:{(!c.Named ? "name" : c.PendingTeaching is not null ? "teaching" : "tactic")}")) +
        " trainees=" + string.Join(",", state.Trainees.Select(t =>
            $"{t.OfficerId}:{t.Stage}:left={t.Countdown}:mentor={t.MentorId}:choices={t.PendingMenu.Length}:flags={t.Flags}"));
}
