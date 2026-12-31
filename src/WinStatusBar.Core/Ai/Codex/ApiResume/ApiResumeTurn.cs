using System.Text.Json;

namespace WinStatusBar.Core.Ai.Codex.ApiResume;

/// <summary>Quando o exec não informa turn_id, procura um único ciclo exec no anexo desta tentativa.</summary>
internal static class ApiResumeTurn
{
    public static string? Read(ApiResumeJob job, RolloutTail? tail)
    {
        if (tail?.ThreadId != job.ThreadId || tail.LastTurnId is not { Length: > 0 } id || id == job.StoppedTurnId ||
            tail.Verdict is RolloutVerdict.Empty or RolloutVerdict.Running || job.RolloutOffset <= 0 ||
            tail.CompleteLength <= job.RolloutOffset || tail.CompleteLength - job.RolloutOffset > CodexRolloutTail.MaxBytes)
            return null;
        try
        {
            using var file = new FileStream(job.RolloutPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length != tail.CompleteLength) return null;
            file.Position = job.RolloutOffset;
            using var lines = new StreamReader(file);
            bool started = false, ended = false;
            while (lines.ReadLine() is { } line)
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (CodexParsers.Str(root, "type") != "event_msg" || !root.TryGetProperty("payload", out var payload)) continue;
                string? type = CodexParsers.Str(payload, "type");
                if (type is not ("task_started" or "task_complete" or "turn_aborted")) continue;
                if (CodexParsers.Str(payload, "turn_id") != id || ended) return null;
                if (type == "task_started")
                {
                    if (started || !payload.TryGetProperty("turn_attribution", out var attr)
                        || CodexParsers.Str(attr, "turn_trigger") != "exec") return null;
                    started = true;
                }
                else if (!started) return null;
                else ended = true;
            }
            return ended ? id : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
    }
}
