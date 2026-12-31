namespace WinStatusBar.Core.Clip;

/// <summary>Usado apenas na thread da interface. Uma conclusão antiga nunca libera o trabalho atual.</summary>
public sealed class EmojiAtlasRequests
{
    private string? requested, published;
    private long generation;
    private bool building;
    public bool Ready => requested != null && published == requested;

    public long Request(string key)
    {
        if (requested == key && (building || Ready)) return 0;
        requested = key;
        building = !Ready;
        ++generation;
        return building ? generation : 0;
    }

    public bool IsCurrent(long job) => building && job == generation;

    public bool Publish(long job)
    {
        if (!IsCurrent(job)) return false;
        published = requested;
        building = false;
        return true;
    }

    public void Failed(long job)
    {
        if (IsCurrent(job)) building = false;
    }
}
