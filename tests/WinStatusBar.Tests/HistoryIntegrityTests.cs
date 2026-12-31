using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

[Collection("SettingsServiceCollection")]
public sealed class HistoryIntegrityTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("wsb-test-history-").FullName;

    public HistoryIntegrityTests() => ConversationStore.CustomFolder = _dir;

    public void Dispose()
    {
        ConversationStore.CustomFolder = null;
        Directory.Delete(_dir, recursive: true);
    }

    private static SavedConversation Initial(string id = "chat") => new()
    {
        Id = id, Target = "local", Title = "example",
        Messages = [new() { Content = "one" }, new() { Role = "assistant", Content = "answer" }]
    };

    [Fact]
    public void DivergentTranscriptsAreBranchedAndRepeatedWritesStayOnTheirBranch()
    {
        ConversationStore.Save(Initial());
        var a = Assert.Single(ConversationStore.List());
        var b = Assert.Single(ConversationStore.List());
        a.Messages.Add(new() { Content = "A" });
        b.Messages.Add(new() { Content = "B" });
        a.Updated = b.Updated = a.Updated.AddMinutes(1);
        Assert.NotNull(ConversationStore.Save(a));
        Assert.NotNull(ConversationStore.Save(b));
        Assert.NotEqual(a.Id, b.Id);
        Assert.NotNull(ConversationStore.Save(b));
        Assert.Equal(new[] { "A", "B" }, ConversationStore.List().Select(c => c.Messages[^1].Content).Order().ToArray());
        b.Messages.Add(new() { Role = "assistant", Content = "more" });
        Assert.NotNull(ConversationStore.Save(b));
        Assert.Equal(2, ConversationStore.List().Count);
    }

    [Fact]
    public void DeletionSurvivesMovingToAnotherComputer()
    {
        var chat = Initial();
        ConversationStore.Save(chat);
        Assert.True(ConversationStore.Delete(chat.Id));
        string second = Path.Combine(_dir, "second");
        var files = Directory.GetFiles(_dir, "*", SearchOption.AllDirectories);
        foreach (string file in files)
        {
            string copy = Path.Combine(second, Path.GetRelativePath(_dir, file));
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(file, copy);
        }
        ConversationStore.CustomFolder = second;
        Assert.False(ConversationStore.WasDeleted(chat.Id));
        Assert.Null(ConversationStore.Save(chat));
        Assert.True(ConversationStore.WasDeleted(chat.Id));
        Assert.NotNull(ConversationStore.Save(Initial("fresh")));
        Assert.Equal("fresh", Assert.Single(ConversationStore.List()).Id);
    }

    [Fact]
    public void FailureToDeleteTheOriginalMustNotHideTheMigratedTranscript()
    {
        var chat = Initial();
        ConversationStore.Save(chat);
        string source = Assert.Single(ConversationStore.PrepareClear().Items).Path;
        using var hold = File.Open(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        chat.Target = "gemini";
        chat.Messages.Add(new() { Content = "more" });
        Assert.NotNull(ConversationStore.Save(chat));
        Assert.True(File.Exists(source));
        var cards = ConversationStore.ListCards(80);
        Assert.Equal(2, cards.Count);
        Assert.All(cards, card => Assert.True(card.Conflict));
        Assert.Empty(ConversationStore.PrepareClear().Items);
        var recovered = Assert.IsType<SavedConversation>(ConversationStore.Open(cards.Single(c => c.Target == "gemini")));
        Assert.Equal("more", recovered.Messages[^1].Content);
        recovered.Messages.Add(new() { Role = "assistant", Content = "recovered" });
        Assert.NotNull(ConversationStore.Save(recovered));
        Assert.NotEqual("chat", recovered.Id);
        Assert.Equal(3, ConversationStore.ListCards(80).Count);
    }

    [Fact]
    public void OldAndNewCardsUseSmallIndexesAndOnlyOpeningChecksTheFullTranscript()
    {
        var chat = Initial();
        chat.Messages.AddRange(Enumerable.Range(0, 1000).Select(_ => new SavedMessage { Content = new string('x', 256) }));
        for (int i = 0; i < 80; i++)
        {
            chat.Id = "chat" + i;
            Assert.NotNull(ConversationStore.Save(chat));
        }
        string[] paths = Directory.GetFiles(Path.Combine(_dir, "IA local"), "*.json");
        Assert.Equal(80, paths.Length);
        var locks = paths.Select(path => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None)).ToList();
        try
        {
            var cards = ConversationStore.ListCards(80);
            Assert.Equal(80, cards.Count);
            var selected = cards[0];
            Assert.Equal(1001, selected.Questions);
            locks.Single(l => l.Name == selected.Version.Path).Dispose();
            Assert.Equal(1002, ConversationStore.Open(selected)!.Messages.Count);
            var stamp = File.GetLastWriteTimeUtc(selected.Version.Path);
            string changed = File.ReadAllText(selected.Version.Path).Replace("example", "another");
            File.WriteAllText(selected.Version.Path, changed);
            File.SetLastWriteTimeUtc(selected.Version.Path, stamp);
            Assert.Null(ConversationStore.Open(selected));
            Assert.False(ConversationStore.Delete(selected.Version.Id, selected.Version));
            Assert.Contains(ConversationStore.ListCards(80), c => c.Title == "another");
        }
        finally { foreach (var hold in locks) hold.Dispose(); }
    }
}
