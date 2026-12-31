using WinStatusBar.Services;
using Xunit;

namespace WinStatusBar.Tests;

// A pasta de teste e o registro de App são globais. Os outros testes de serviço não podem usá-los
// durante esta classe. O Parallel.For abaixo continua exercitando os gravadores simultâneos.
[Collection("SettingsServiceCollection")]
public class ConversationStoreTests
{
    [Fact]
    public async Task DeletionLookupDoesNotWaitForDiskWrites()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            ConversationStore.Save(new() { Id = "gone", Target = "local" });
            Assert.True(ConversationStore.Delete("gone"));
            // Simula o OneDrive bloqueado durante uma gravação, sem acessar a rede.
            var gate = Assert.IsType<System.Threading.Lock>(typeof(ConversationStore)
                .GetField("WriteGate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null));
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var release = new ManualResetEventSlim();
            var writer = Task.Factory.StartNew(() =>
            {
                lock (gate)
                {
                    entered.SetResult();
                    release.Wait(TimeSpan.FromSeconds(15));
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var result = await Task.Run(() => (ConversationStore.WasDeleted("gone"), ConversationStore.WasDeleted("active")))
                    .WaitAsync(TimeSpan.FromSeconds(3));
                Assert.Equal((true, false), result);
            }
            finally { release.Set(); await writer; }
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void LateSummaryCannotReplaceAnotherTurnsMessagesEvenWithANewerTimestamp()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            var first = new SavedConversation
            {
                Id = "chat", Target = "local",
                Messages = [new() { Content = "first" }, new() { Role = "assistant", Content = "one" }]
            };
            string root = Assert.IsType<string>(ConversationStore.Save(first));
            var transcript = first.Messages.Select(m => (m.Role, m.Content)).ToArray();
            var reopened = Assert.Single(ConversationStore.List());
            reopened.Messages.Add(new() { Content = "next" });
            reopened.Messages.Add(new() { Role = "assistant", Content = "two" });
            reopened.Updated = first.Updated.AddMinutes(1);
            ConversationStore.Save(reopened);
            Assert.False(ConversationStore.SaveSummary(root, first.Id, first.Created, transcript, "late"));
            first.Updated = reopened.Updated.AddMinutes(1);
            Assert.Null(ConversationStore.Save(first));
            var current = Assert.Single(ConversationStore.List());
            Assert.Equal(4, current.Messages.Count);
            Assert.Equal("two", current.Messages[^1].Content);
            Assert.Null(current.AiSummary);
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SummaryUpdatesOnlyTheMatchingTranscriptAndKeepsTheCurrentMetadata()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            var chat = new SavedConversation
            {
                Id = "chat", Target = "local", Session = "session", ImportedToApp = true,
                Messages = [new() { Content = "question" }, new() { Role = "assistant", Content = "answer" }]
            };
            string root = Assert.IsType<string>(ConversationStore.Save(chat));
            var transcript = chat.Messages.Select(m => (m.Role, m.Content)).ToArray();
            bool Update() => ConversationStore.SaveSummary(root, chat.Id, chat.Created, transcript, "summary");
            Assert.False(ConversationStore.SaveSummary(root, chat.Id, chat.Created,
                [("user", "question"), ("assistant", "different")], "other"));
            Assert.True(Update());
            var saved = Assert.Single(ConversationStore.List());
            Assert.Equal("summary", saved.Summary);
            Assert.Equal("summary", saved.AiSummary);
            Assert.Equal(chat.Updated, saved.Updated);
            Assert.Equal("session", saved.Session);
            Assert.True(saved.ImportedToApp);
            ConversationStore.CustomFolder = Path.Combine(dir, "other");
            ConversationStore.Save(chat);
            Assert.False(Update());
            Assert.Null(Assert.Single(ConversationStore.List()).AiSummary);
            ConversationStore.CustomFolder = dir;
            Assert.True(ConversationStore.Delete(chat.Id));
            Assert.False(Update());
            Assert.Empty(ConversationStore.List());
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void HistoryOperationsLeaveOtherJsonAndConflictsUntouched()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            string In(string name) => Path.Combine(dir, name);
            Directory.CreateDirectory(In("Codex"));
            Directory.CreateDirectory(In("Outra pasta"));
            string Chat(string id) => System.Text.Json.JsonSerializer.Serialize(new SavedConversation { Id = id, Target = "codex", Title = "chat" });
            var unrelated = new Dictionary<string, string>
            {
                ["settings.json"] = """{"Theme":"Light"}""",
                ["other.json"] = Chat("different"),
                ["Codex/foreign.json"] = """{"Id":"foreign","Title":"Other","Target":"codex","Messages":[]}""",
                ["Codex/broken.json"] = "{",
                ["Outra pasta/valid.json"] = Chat("valid"),
                ["conflict.json"] = Chat("conflict"),
                ["Codex/conflict.json"] = Chat("conflict").Replace("chat", "old"),
                ["Codex/good.json.tmp"] = "foreign temporary file",
            };
            foreach (var (name, json) in unrelated) File.WriteAllText(In(name), json);
            File.WriteAllText(In("good.json"), Chat("good"));
            Assert.Equal(1, ConversationStore.Categorize());
            Assert.Equal("good", Assert.Single(ConversationStore.List()).Id);
            foreach (var id in new[] { "foreign", "settings", "broken", "conflict", "valid" })
                ConversationStore.Delete(id);
            foreach (var id in new[] { "foreign", "broken", "conflict", "good" })
                ConversationStore.Save(new() { Id = id, Title = "new", Target = "codex" });
            ConversationStore.Clear();
            Assert.False(File.Exists(In("Codex/good.json")));
            foreach (var (name, json) in unrelated) Assert.Equal(json, File.ReadAllText(In(name)));
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ConfirmationIsBoundToTheExactFileEvenIfTheSizeAndDateAreUnchanged()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            ConversationStore.Save(new() { Id = "c1", Title = "first", Target = "local" });
            var shown = Assert.Single(ConversationStore.List());
            var plan = ConversationStore.PrepareClear();
            string file = Assert.Single(plan.Items).Path;
            var stamp = File.GetLastWriteTimeUtc(file);
            using (var held = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.False(ConversationStore.Delete(shown.Id, shown.VersionOnDisk));
            File.WriteAllText(file, File.ReadAllText(file).Replace("first", "later"));
            File.SetLastWriteTimeUtc(file, stamp);
            Assert.False(ConversationStore.Delete(shown.Id, shown.VersionOnDisk));
            Assert.Equal(0, ConversationStore.Clear(plan));
            Assert.Equal("later", Assert.Single(ConversationStore.List()).Title);
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ClearUsesTheConfirmedTotalAndPreservesNewAndChangedChats()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            for (int n = 0; n < 81; n++)
                ConversationStore.Save(new() { Id = $"c{n}", Title = "chat", Target = "local" });
            Assert.Equal(80, ConversationStore.List(80).Count);
            var plan = ConversationStore.PrepareClear();
            Assert.Equal(81, plan.Items.Count);
            ConversationStore.Save(new() { Id = "c25", Title = "changed since confirmation", Target = "local" });
            ConversationStore.Save(new() { Id = "new", Title = "new", Target = "local" });
            Assert.Equal(80, ConversationStore.Clear(plan));
            Assert.True(ConversationStore.WasDeleted("c1"));
            Assert.False(ConversationStore.WasDeleted("c25"));
            Assert.False(ConversationStore.WasDeleted("new"));
            ConversationStore.Save(new() { Id = "c1", Title = "late summary", Target = "local" });
            Assert.Equal(new[] { "c25", "new" }, ConversationStore.List().Select(c => c.Id).Order().ToArray());
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void QueuedSummaryCannotRecreateDeletedChat()
    {
        string dir = Directory.CreateTempSubdirectory("wsb-chat-").FullName;
        ConversationStore.CustomFolder = dir;
        try
        {
            var conversation = new SavedConversation { Id = "late", Title = "original", Target = "local" };
            ConversationStore.Save(conversation);
            ConversationStore.Delete(conversation.Id);
            conversation.AiSummary = "late summary";
            conversation.Updated = DateTimeOffset.Now;
            ConversationStore.Save(conversation);
            Assert.Empty(ConversationStore.List());
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void OlderQueuedSaveCannotOverwriteNewerConversation()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString());
        ConversationStore.CustomFolder = dir;
        try
        {
            var now = DateTimeOffset.UtcNow;
            ConversationStore.Save(new() { Id = "test", Title = "latest", Updated = now });
            ConversationStore.Save(new() { Id = "test", Title = "old", Updated = now.AddMinutes(-1) });
            Assert.Equal("latest", Assert.Single(ConversationStore.List()).Title);
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ConcurrentSavesAllReachDiskWithoutTemporaryFileCollisions()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString());
        ConversationStore.CustomFolder = dir;
        try
        {
            App.Messages.Clear();
            // Mesma versão para que a regra que descarta títulos mais antigos não dispense gravações.
            var now = DateTimeOffset.UtcNow;
            var saved = new string?[100];
            Parallel.For(0, saved.Length, i => saved[i] = ConversationStore.Save(new()
                { Id = "test", Target = "local", Title = i.ToString(), Created = now, Updated = now }));
            Assert.Empty(App.Messages);
            Assert.All(saved, folder => Assert.Equal(dir, folder));
            Assert.Equal("test", Assert.Single(ConversationStore.List()).Id);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp", SearchOption.AllDirectories));
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void SavesIntoTheServiceFolderAndCategorizesOldRootFiles()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString());
        ConversationStore.CustomFolder = dir;
        try
        {
            ConversationStore.Save(new() { Id = "a", Title = "gemini", Target = "gemini" });
            Assert.True(File.Exists(Path.Combine(dir, "Gemini", "a.json")));
            // Conversa antiga gravada na raiz (versões anteriores): a categorização move para a pasta do serviço.
            File.WriteAllText(Path.Combine(dir, "b.json"), System.Text.Json.JsonSerializer.Serialize(new SavedConversation { Id = "b", Title = "local", Target = "local" }));
            Assert.Equal(2, ConversationStore.List().Count);
            Assert.Equal(1, ConversationStore.Categorize());
            Assert.True(File.Exists(Path.Combine(dir, "IA local", "b.json")));
            Assert.False(File.Exists(Path.Combine(dir, "b.json")));
            ConversationStore.Delete("b");
            Assert.Single(ConversationStore.List());
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void ServiceFolderFileIsFoundWithoutLosingOrderingOrTheMoveWhenTheTargetChanges()
    {
        string dir = Path.Combine(Path.GetTempPath(), "WinStatusBar.Tests", Guid.NewGuid().ToString());
        ConversationStore.CustomFolder = dir;
        try
        {
            var now = DateTimeOffset.UtcNow;
            // No lugar esperado (pasta do serviço): o salvamento atrasado continua sem poder passar por cima.
            ConversationStore.Save(new() { Id = "c", Title = "latest", Target = "gemini", Updated = now });
            ConversationStore.Save(new() { Id = "c", Title = "old", Target = "gemini", Updated = now.AddMinutes(-1) });
            Assert.Equal("latest", Assert.Single(ConversationStore.List()).Title);

            // A conversa trocou de IA: o arquivo não está no lugar esperado, a busca o encontra e ele é movido.
            ConversationStore.Save(new() { Id = "c", Title = "moved", Target = "codex", Updated = now.AddMinutes(1) });
            Assert.True(File.Exists(Path.Combine(dir, "Codex", "c.json")));
            Assert.False(File.Exists(Path.Combine(dir, "Gemini", "c.json")));
            Assert.Equal("moved", Assert.Single(ConversationStore.List()).Title);

            // Arquivo antigo na raiz e salvamento novo: fica só o da pasta do serviço.
            File.WriteAllText(Path.Combine(dir, "d.json"), System.Text.Json.JsonSerializer.Serialize(new SavedConversation { Id = "d", Title = "root", Target = "local", Updated = now }));
            ConversationStore.Save(new() { Id = "d", Title = "newer", Target = "local", Updated = now.AddMinutes(1) });
            Assert.False(File.Exists(Path.Combine(dir, "d.json")));
            Assert.True(File.Exists(Path.Combine(dir, "IA local", "d.json")));
            Assert.Equal(2, ConversationStore.List().Count);
        }
        finally
        {
            ConversationStore.CustomFolder = null;
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
