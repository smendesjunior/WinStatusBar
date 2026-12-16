using System.Text.Json;
using WinStatusBar.Core.Ai.Antigravity;
using Xunit;

namespace WinStatusBar.Tests;

/// <summary>Painel "Models &amp; Quota" do agy 1.5.9 (/usage), como apareceu em 14/11/2026.</summary>
public class AntigravityQuotaTests
{
    private const string Screen = """
        ▀▀▀▀▀▀       pessoa@gmail.com (Antigravity Starter Quota)
        ▀▀▀▀▀▀▀▀      Gemini 3.8 Flash (High)
        ? for shortcutsauto · Gemini 3.8 Flash · high
        /usage
        usage  View model quota usage
        └ Models & Quota
          Account: pessoa@gmail.com
        GEMINI MODELS
          Models within this group: Gemini 3.8 Flash
          Weekly Limit Remaining
        [██████████████████████████████████████████████░░░░] 92.39%
        Refreshes in 167h 29m
        CLAUDE AND GPT MODELS
          Models within this group: Claude Sonnet 4.6, Claude Opus 4.6, GPT-OSS 120B
          Weekly Limit Remaining
        [████████████████████████████████████████████████░░] 95.80%
        Refreshes in 167h 34m
          │Within each group, models share a weekly limit. Quota is consumed
          │proportionally to the cost of the tokens.
          ↑/↓ Scroll · pgup/pgdown Page · ctrl+end Bottom · ctrl+home Top · esc Close
        """;

    [Fact]
    public void Saida_estruturada_exibe_horas_antes_de_dias_em_cada_grupo()
    {
        var snapshot = Assert.IsType<AntigravityQuota.Snapshot>(AntigravityQuota.Parse("""
            {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[
                {"name":"Gemini Models","description":"Models within this group: Gemini 4 Neon",
                 "buckets":[{"window":"weekly","remaining_fraction":0.585858},{"window":"5h","remaining_fraction":0.8}]},
                {"name":"Claude and GPT models","buckets":[{"window":"weekly","remaining_fraction":0.5},{"window":"5h","remaining_fraction":1}]}
            ]}}}
            """));
        Assert.True(snapshot.SignedIn);
        Assert.Equal(("Antigravity 5h", "Antigravity 7d"), AntigravityQuota.BarLabels(snapshot));
        Assert.Equal(new[] { "Gemini 5h", "Gemini 7d", "Claude e GPT 5h", "Claude e GPT 7d" },
            snapshot.Groups.Select(AntigravityQuota.GroupLabel));
        Assert.Collection(snapshot.Groups,
            gemini =>
            {
                Assert.Equal("Gemini", gemini.Name);
                Assert.Equal("Gemini 4 Neon", gemini.Models);
                Assert.Equal("Limite de 5 horas", gemini.Limit);
                Assert.Equal(80, gemini.RemainingPercent);
            },
            gemini =>
            {
                Assert.Equal("Gemini", gemini.Name);
                Assert.Equal("Limite semanal", gemini.Limit);
                Assert.Equal(58.5858, gemini.RemainingPercent, 4);
            },
            claude =>
            {
                Assert.Equal("Claude e GPT", claude.Name);
                Assert.Equal("Limite de 5 horas", claude.Limit);
                Assert.Equal(100, claude.RemainingPercent);
            },
            claude =>
            {
                Assert.Equal("Claude e GPT", claude.Name);
                Assert.Equal(50, claude.RemainingPercent);
            });
    }

    [Fact]
    public void Renovacao_antecipa_a_leitura_mesmo_apos_reabrir_a_barra()
    {
        var reset = new DateTimeOffset(2026, 12, 16, 12, 30, 0, TimeSpan.Zero);
        var snapshot = AntigravityQuota.Parse("""
            {"status":"SUCCESS","command":{"name":"usage","data":{"groups":[
                {"name":"Gemini Models","buckets":[
                    {"window":"5h","remaining_fraction":0.6,"reset_time":"2026-12-16T17:00:00Z"},
                    {"window":"weekly","remaining_fraction":0,"reset_time":"2026-12-16T09:30:00-03:00"}]}
            ]}}}
            """);
        Assert.NotNull(snapshot);
        var cached = JsonSerializer.Deserialize<AntigravityQuota.Snapshot>(JsonSerializer.Serialize(snapshot));
        Assert.NotNull(cached);
        cached = cached with { Updated = reset.AddSeconds(-30) };
        Assert.False(AntigravityQuota.IsDue(cached, reset.AddTicks(-1)));
        Assert.True(AntigravityQuota.IsDue(cached, reset));
        // Se o agy ainda informar a janela anterior, o novo ciclo deve respeitar o intervalo normal.
        Assert.False(AntigravityQuota.IsDue(cached with { Updated = reset }, reset.AddSeconds(1)));
    }

    [Fact]
    public void Contagem_guardada_no_cache_nao_congela_apos_renovacao()
    {
        var cached = JsonSerializer.Deserialize<AntigravityQuota.Group>("""
            {"Name":"Gemini","Models":"","Limit":"Limite de 5 horas","RemainingPercent":0,
             "Refresh":"1h 30m","ResetTime":"2000-01-01T12:00:00Z"}
            """);
        Assert.NotNull(cached);
        Assert.Null(cached.Refresh);
    }

    [Fact]
    public void Contagem_diminui_sem_outra_consulta_e_nao_mostra_zero_antes_da_renovacao()
    {
        var reset = DateTimeOffset.UnixEpoch.AddHours(2);
        Assert.Equal("2h 0m", AntigravityQuota.Countdown(reset, DateTimeOffset.UnixEpoch));
        Assert.Equal("1h 59m", AntigravityQuota.Countdown(reset, DateTimeOffset.UnixEpoch.AddMinutes(1)));
        Assert.Equal("0h 1m", AntigravityQuota.Countdown(reset, reset.AddSeconds(-5)));
        Assert.Null(AntigravityQuota.Countdown(reset, reset));
    }

    [Fact]
    public void Painel_legado_exibe_horas_antes_de_dias()
    {
        var snapshot = AntigravityQuota.Parse("""
            Models & Quota
            GEMINI MODELS
            Weekly Limit Remaining
            60%
            Refreshes in 100h
            Five Hour Limit Remaining
            20%
            Refreshes in 2h
            """)!;

        Assert.Equal(new[] { "Antigravity 5h", "Antigravity 7d" }, snapshot.Groups.Select(AntigravityQuota.CompactLabel));
        Assert.Equal(snapshot.Updated.AddHours(2), snapshot.Groups[0].ResetTime);
        Assert.Equal(snapshot.Updated.AddHours(100), snapshot.Groups[1].ResetTime);
    }

    [Theory]
    [InlineData("""{"status":"ERROR","error":"connection timed out"}""")]
    [InlineData("""{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","buckets":[{"window":"weekly","remaining_fraction":1.2}]}]}}}""")]
    public void Saida_estruturada_sem_cota_valida_nao_gera_snapshot(string output)
        => Assert.Null(AntigravityQuota.Parse(output));

    [Fact]
    public void Painel_de_cota_vira_grupos()
    {
        var s = AntigravityQuota.Parse(Screen)!;
        Assert.Equal("pessoa@gmail.com", s.Account);
        Assert.Equal("Antigravity Starter Quota", s.Plan);
        Assert.Equal(2, s.Groups.Count);
        Assert.Equal(("Gemini", 92.39, "167h 29m"), (s.Groups[0].Name, s.Groups[0].RemainingPercent, s.Groups[0].Refresh));
        Assert.Equal("Claude e GPT", s.Groups[1].Name);
        Assert.Equal(95.80, s.Groups[1].RemainingPercent);
        Assert.Equal("Weekly Limit", s.Groups[1].Limit);
        Assert.Equal(("Antigravity 7d · 1", "Antigravity 7d · 2"), AntigravityQuota.BarLabels(s));
        Assert.Equal(("Antigravity 7d", ""), AntigravityQuota.BarLabels(s with { Groups = [s.Groups[0]] }));
        Assert.StartsWith("Claude Sonnet 4.6", s.Groups[1].Models);
        Assert.Equal("Antigravity: Gemini 7d 92 % · Claude e GPT 7d 96 % restantes", AntigravityQuota.MenuText(s, remaining: true));
        Assert.Equal("Antigravity: Gemini 7d 8 % · Claude e GPT 7d 4 % usados", AntigravityQuota.MenuText(s, remaining: false));
    }

    [Fact]
    public void Plano_desenhado_em_outra_posicao_da_tela()
    {
        string raw = "\x1b[3;22Hpessoa@gmail.com\x1b[14;3H? for shortcuts\x1b[3;42H (Antigravity Starter Quota)\x1b[14;3H"
                     + "\nModels & Quota\nGEMINI MODELS\nWeekly Limit Remaining\n[█░] 10%\nRefreshes in 1h 2m";
        var s = AntigravityQuota.Parse(raw)!;
        Assert.Equal("pessoa@gmail.com", s.Account);
        Assert.Equal("Antigravity Starter Quota", s.Plan);
    }

    [Fact]
    public void Sem_painel_nao_inventa_cota()
    {
        Assert.Null(AntigravityQuota.Parse("? for shortcuts\n/usage\nusage  View model quota usage"));
    }

    [Fact]
    public void Sequencias_do_terminal_sao_limpas()
    {
        string raw = "\x1b[?25l\x1b[12;1H\x1b[1mGEMINI MODELS\x1b[0m\x1b[13;3HWeekly Limit Remaining\x1b[14;1H[███░] 50.5%\x1b[15;1HRefreshes in 3h 5m\x1b]0;agy\x07";
        string clean = AntigravityQuota.Clean(raw);
        Assert.Contains("GEMINI MODELS\n", clean);
        Assert.DoesNotContain('\x1b', clean); // como caractere: a comparação de texto com cultura ignora caracteres de controle
        var s = AntigravityQuota.Parse("Models & Quota\n" + clean)!;
        Assert.Equal(50.5, s.Groups[0].RemainingPercent);
    }

    [Fact]
    public void Tempo_de_renovacao_curto()
    {
        Assert.Equal("6 d 23 h", AntigravityQuota.ShortRefresh("167h 29m"));
        Assert.Equal("3 h 5 min", AntigravityQuota.ShortRefresh("3h 5m"));
        Assert.Equal("12 min", AntigravityQuota.ShortRefresh("12m"));
    }

    [Fact]
    public void Tela_de_login_e_reconhecida()
    {
        Assert.True(AntigravityQuota.AsksForLogin("Welcome!\nSign in with Google to continue"));
        Assert.False(AntigravityQuota.AsksForLogin("? for shortcuts"));
    }
}
