using System.Collections.ObjectModel;

namespace WinStatusBar.Core.Clip;

/// <summary>Conserva os contêineres e as miniaturas na operação comum de inserir, mover ou excluir um cartão.</summary>
public static class ClipBarChanges
{
    public static bool Apply<T>(ObservableCollection<T> current, IReadOnlyList<T> next) where T : class
    {
        if (Math.Abs(current.Count - next.Count) > 1) return false;
        int first = 0;
        while (first < Math.Min(current.Count, next.Count) && current[first] == next[first]) first++;
        int oldEnd = current.Count - 1, end = next.Count - 1;
        while (oldEnd >= first && end >= first && current[oldEnd] == next[end]) { oldEnd--; end--; }

        if (oldEnd < first && end < first) return true;
        if (oldEnd < first) { current.Insert(first, next[first]); return true; }
        if (end < first) { current.RemoveAt(first); return true; }
        if (oldEnd != end) return false;

        // Ao atingir o limite, a cópia nova entra no início e a mais antiga sai no fim.
        // Não dar Reset no ItemsStackPanel só porque a quantidade ficou igual.
        if (first == 0 && end > 0 && current[end] != next[first] && current[0] == next[1])
        {
            for (int i = 1; i < end; i++) if (current[i] != next[i + 1]) return false;
            current.RemoveAt(end);
            current.Insert(0, next[0]);
            return true;
        }

        bool toFront = next[first] == current[end], toBack = current[first] == next[end];
        for (int i = first; i < end && (toFront || toBack); i++)
        {
            toFront &= current[i] == next[i + 1];
            toBack &= current[i + 1] == next[i];
        }
        if (toFront) current.Move(end, first);
        else if (toBack) current.Move(first, end);
        else return false;
        return true;
    }
}
