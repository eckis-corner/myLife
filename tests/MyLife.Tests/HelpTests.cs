using System.Globalization;
using System.Text.RegularExpressions;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using MyLife.Client.Components;
using MyLife.Client.Help;
using MyLife.Client.Layout;
using MyLife.Client.Pages;
using MyLife.Client.Services;
using MyLife.Crypto;

namespace MyLife.Tests;

/// <summary>
/// Hilfefenster mit Ersten Schritten und Anleitung (139, 148): Beide Sprachen sind gleich gegliedert, alle Texte bleiben im erlaubten
/// Markdown, Verweise führen ins Leere nie, und die beiden Menüpunkte stehen ganz unten direkt über „Konto“.
/// </summary>
public sealed partial class HelpTests : BunitContext
{
    public HelpTests()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        Services.AddScoped<HelpState>();
    }

    public static TheoryData<string> Languages => new() { "de", "en" };

    [Fact]
    public void BothLanguagesHaveTheSameStructure()
    {
        var german = HelpContent.All["de"];
        var english = HelpContent.All["en"];

        Assert.Equal(german.Tutorial.Select(c => (c.Id, string.Join(',', c.Topics))), english.Tutorial.Select(c => (c.Id, string.Join(',', c.Topics))));
        Assert.Equal(
            german.Tutorial.SelectMany(c => c.Steps.Select(s => (c.Id, c.Role, s.Check, s.Page))),
            english.Tutorial.SelectMany(c => c.Steps.Select(s => (c.Id, c.Role, s.Check, s.Page))));
        Assert.Equal(german.Guide.Select(p => p.Id), english.Guide.Select(p => p.Id));
        Assert.Equal(
            german.Guide.SelectMany(p => p.Topics).Select(t => (t.Id, t.Page, t.Steps.Length, t.Notes.Length)),
            english.Guide.SelectMany(p => p.Topics).Select(t => (t.Id, t.Page, t.Steps.Length, t.Notes.Length)));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void IdsAreUniqueAndReferencesResolve(string language)
    {
        var texts = HelpContent.All[language];
        var topics = texts.Guide.SelectMany(p => p.Topics).ToList();

        Assert.Empty(texts.Tutorial.GroupBy(c => c.Id).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(texts.Guide.GroupBy(p => p.Id).Where(g => g.Count() > 1).Select(g => g.Key));
        Assert.Empty(topics.GroupBy(t => t.Id).Where(g => g.Count() > 1).Select(g => g.Key));

        var ids = topics.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var dangling = texts.Tutorial.SelectMany(c => c.Topics.Where(t => !ids.Contains(t)).Select(t => $"{c.Id} → {t}"));
        Assert.Empty(dangling);
        Assert.All(topics, t => Assert.NotEmpty(t.Steps));
        Assert.All(texts.Tutorial, c => Assert.NotEmpty(c.Topics));
        Assert.All(texts.Tutorial, c => Assert.NotEmpty(c.Steps));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void AllTextsAreAllowedMarkdown(string language)
    {
        var texts = HelpContent.All[language];
        var all = texts.Tutorial.SelectMany(c => c.Steps.Select(x => (c.Id, x.Text)).Prepend((c.Id, c.Intro)))
            .Concat(texts.Guide.SelectMany(p => p.Topics).SelectMany(t =>
                new[] { t.Intro }.Concat(t.Steps).Concat(t.Notes).Select(text => (t.Id, text))));

        var errors = all.SelectMany(x => HelpMarkdown.Validate(x.Item2).Select(e => $"{x.Item1}: {e}")).ToList();

        Assert.Empty(errors);
    }

    [Fact]
    public void EnglishContainsNoGerman()
    {
        var texts = HelpContent.All["en"];
        var all = texts.Tutorial.SelectMany(c => c.Steps.SelectMany(x => new[] { x.Title, x.Text }).Concat([c.Title, c.Intro]))
            .Concat(texts.Guide.SelectMany(p => new[] { p.Title, p.Description }))
            .Concat(texts.Guide.SelectMany(p => p.Topics).SelectMany(t =>
                new[] { t.Title, t.Who, t.Intro, t.PageName ?? string.Empty }.Concat(t.Steps).Concat(t.Notes)));

        Assert.DoesNotContain(all, text => Umlaut().IsMatch(text));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void AdministrationComesLast(string language)
    {
        var texts = HelpContent.All[language];

        Assert.Equal(HelpContent.AdministrationChapter, texts.Tutorial[^1].Id);
        Assert.Equal(HelpContent.AdministrationPart, texts.Guide[^1].Id);
    }

    /// <summary>Jede Seite, auf die ein Thema verweist, gibt es im Client.</summary>
    [Fact]
    public void LinkedPagesExist()
    {
        var root = ResourceParityTests.FindRepositoryRoot();
        var routes = Directory.GetFiles(Path.Combine(root, "src", "MyLife.Client", "Pages"), "*.razor", SearchOption.AllDirectories)
            .SelectMany(f => Route().Matches(File.ReadAllText(f)).Select(m => m.Groups[1].Value.TrimStart('/')))
            .ToHashSet(StringComparer.Ordinal);

        var missing = HelpContent.All["de"].Guide.SelectMany(p => p.Topics)
            .Where(t => t.Page is not null && !routes.Contains(t.Page == "./" ? string.Empty : t.Page.Split('?')[0]))
            .Select(t => $"{t.Id} → {t.Page}");

        Assert.Empty(missing);
        Assert.Contains("tutorial", routes);
        Assert.Contains("guide", routes);
    }

    [Fact]
    public void MarkdownIsEncodedAndRendered()
    {
        var html = HelpMarkdown.ToHtml("""
            Text mit **fett** und <script>alert(1)</script>.

            - eins
            - zwei

            1. erstens
            2. zweitens

            > Hinweis

            | A | B |
            | --- | --- |
            | `x` | y |
            """);

        Assert.Contains("<strong>fett</strong>", html);
        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("<ul><li>eins</li><li>zwei</li></ul>", html);
        Assert.Contains("<ol><li>erstens</li><li>zweitens</li></ol>", html);
        Assert.Contains("<blockquote>Hinweis</blockquote>", html);
        Assert.Contains("<th>A</th>", html);
        Assert.Contains("<td><code>x</code></td>", html);
        Assert.NotEmpty(HelpMarkdown.Validate("- Liste\nText"));
        Assert.NotEmpty(HelpMarkdown.Validate("**offen"));
    }

    /// <summary>Alle Themen, die Seiten und Dialoge dem Hilfefenster nennen, gibt es in der Anleitung.</summary>
    [Fact]
    public void WindowHelpNamesExistingTopics()
    {
        var ids = HelpContent.All["de"].Guide.SelectMany(p => p.Topics).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var sources = Directory.GetFiles(Path.Combine(ResourceParityTests.FindRepositoryRoot(), "src", "MyLife.Client"), "*.razor", SearchOption.AllDirectories);
        var named = sources.Where(f => !f.EndsWith("HelpDialogTitle.razor", StringComparison.Ordinal)).SelectMany(f => WindowHelpTopics().Matches(File.ReadAllText(f))
            .SelectMany(m => TopicList().Matches(m.Groups[1].Value.Contains('?') ? string.Join(' ', Quoted().Matches(m.Groups[1].Value)) : m.Groups[1].Value))
            .Select(m => (File: Path.GetFileName(f), Topic: m.Value))).ToList();

        Assert.NotEmpty(named);
        Assert.DoesNotContain(named, n => !ids.Contains(n.Topic));
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("object/*", "object/4711?tab=1", true)]
    [InlineData("object/*", "object/new/bankAccount", false)]
    [InlineData("payments|search", "search?q=x", true)]
    [InlineData("payments|search", "", false)]
    [InlineData(null, "", false)]
    public void PagePatternsMatchExactlyOneSegment(string? pattern, string address, bool expected) =>
        Assert.Equal(expected, HelpState.PageMatches(pattern, address));

    /// <summary>Die alte Adresse des Tutorials öffnet das Modul im Hilfefenster, auch ohne Anmeldung, und führt zur Anleitung.</summary>
    [Fact]
    public void TheTutorialAddressOpensTheModuleInThePanel()
    {
        AddAuthorization();
        var panel = Render<HelpPanel>();
        Open<TutorialPage>("tutorial?chapter=notfallzugang");

        panel.WaitForAssertion(() => Assert.Equal("Der Notfallzugang", panel.Find("[data-testid=chapter-title]").TextContent));
        Assert.Contains(panel.FindAll("a"), a => a.GetAttribute("href") == "guide?topic=lebenszeichen");
        Assert.EndsWith("/guide", Services.GetRequiredService<NavigationManager>().Uri, StringComparison.Ordinal);
    }

    /// <summary>„Hilfe“ zeigt die Themen der Seite; ein offener Dialog geht vor, danach gilt wieder die Seite.</summary>
    [Fact]
    public async Task ThePanelFollowsPageTabAndDialog()
    {
        AddAuthorization();
        var help = Services.GetRequiredService<HelpState>();
        var panel = Render<HelpPanel>();
        Assert.Empty(panel.FindAll("[data-testid=help-title]"));

        var dialog = new HelpContext("Dialog", ["anmelden"], HelpContextKind.Dialog);
        var tab = new HelpContext(null, ["suche"], HelpContextKind.Tab);
        await panel.InvokeAsync(() => help.ToggleHelpAsync());
        await panel.InvokeAsync(() => help.Register(new HelpContext("Seite", ["passkeys", "suche"], HelpContextKind.Page)));
        panel.WaitForAssertion(() => Assert.Equal("Seite", panel.Find("[data-testid=help-title]").TextContent));
        Assert.NotNull(panel.Find("[data-testid=help-topic-passkeys]"));

        await panel.InvokeAsync(() => help.Register(tab));
        Assert.Equal(["suche", "passkeys"], help.Topics);

        await panel.InvokeAsync(() => help.Register(dialog));
        Assert.Equal(["anmelden"], help.Topics);
        panel.WaitForAssertion(() => Assert.Equal("Dialog", panel.Find("[data-testid=help-title]").TextContent));

        await panel.InvokeAsync(() => help.Unregister(dialog));
        await panel.InvokeAsync(() => help.Unregister(tab));
        Assert.Equal(["passkeys", "suche"], help.Topics);
    }

    /// <summary>Das Fragezeichen in der Titelzeile eines Dialogs öffnet die Hilfe zum Dialog; mit dem Dialog meldet sie sich ab.</summary>
    [Fact]
    public async Task DialogsHaveTheirOwnHelp()
    {
        AddAuthorization();
        var help = Services.GetRequiredService<HelpState>();
        Render<MudPopoverProvider>();
        var provider = Render<MudDialogProvider>();
        IDialogReference? dialog = null;
        await provider.InvokeAsync(async () => dialog = await Services.GetRequiredService<IDialogService>().ShowAsync<PdfPasswordDialog>("Ein Dialog"));

        await provider.WaitForElement("[data-testid=dialog-help]").ClickAsync(new());
        Assert.True(help.ShowsHelp);
        Assert.Equal("Ein Dialog", help.Current?.Title);
        Assert.Contains("notfallordner", help.Topics);

        await provider.InvokeAsync(() => dialog!.Close());
        provider.WaitForAssertion(() => Assert.Null(help.Current));
    }

    /// <summary>Schritte hakt man ab; den Besuch einer Seite und das Öffnen der Hilfe erkennt das Fenster selbst.</summary>
    [Fact]
    public async Task StepsAreTickedByHandAndAutomatically()
    {
        AddAuthorization();
        var help = Services.GetRequiredService<HelpState>();
        var navigation = Services.GetRequiredService<NavigationManager>();
        var chapter = HelpContent.Current.Tutorial[0];
        var panel = Render<HelpPanel>();
        await panel.InvokeAsync(() => help.ShowFirstStepsAsync());
        await panel.Find($"[data-testid=chapter-{chapter.Id}]").ClickAsync(new());

        await panel.Find("[data-testid=step-0] input").ChangeAsync(new() { Value = true });
        Assert.True(help.IsDone(chapter.Id, 0));

        await panel.InvokeAsync(() => navigation.NavigateTo("guide"));
        panel.WaitForAssertion(() => Assert.True(help.IsDone(chapter.Id, Array.FindIndex(chapter.Steps, s => s.Page == "guide"))));

        await panel.InvokeAsync(() => help.ShowAsync(HelpTab.Help));
        Assert.True(help.IsDone(chapter.Id, Array.FindIndex(chapter.Steps, s => s.Check == StepCheck.HelpOpened)));
        Assert.Equal(3, help.DoneCount(chapter));

        await panel.InvokeAsync(() => help.RestartAsync(chapter.Id));
        Assert.Equal(0, help.DoneCount(chapter));
    }

    /// <summary>Beim ersten Mal gehen die Ersten Schritte von selbst auf; danach gilt, was der Browser für das Konto gespeichert hat.</summary>
    [Fact]
    public async Task ThePanelOpensOnceAndThenRemembers()
    {
        JSInterop.Setup<bool>("myLife.hasRoomForHelp").SetResult(true);
        JSInterop.Setup<string?>("myLife.getHelpState", "bea").SetResult("""{"Open":false,"FirstSteps":true,"Chapter":"anmelden","Done":{"anmelden":[1]}}""");
        JSInterop.Setup<string?>("myLife.getHelpState", "cem").SetResult("kaputt");
        var help = Services.GetRequiredService<HelpState>();

        await help.LoadAsync("anna");
        Assert.True(help.IsOpen);
        Assert.Equal(HelpContent.WelcomeChapter, help.ChapterId);
        JSInterop.VerifyInvoke("myLife.setHelpState");

        await help.LoadAsync(null);
        Assert.False(help.IsOpen);

        await help.LoadAsync("bea");
        Assert.False(help.IsOpen);
        Assert.True(help.IsDone("anmelden", 1));

        await help.LoadAsync("cem");
        Assert.False(help.IsDone("anmelden", 1));
    }

    /// <summary>Angemeldet sieht man nur Module, die man ausführen kann; die Einstellungen der Instanz also nur als Administrator.</summary>
    [Fact]
    public async Task ModulesFollowTheRole()
    {
        var authorization = AddAuthorization();
        authorization.SetAuthorized("Bea");
        var help = Services.GetRequiredService<HelpState>();

        var panel = Render<HelpPanel>();
        await panel.InvokeAsync(() => help.ShowFirstStepsAsync());
        Assert.Empty(panel.FindAll($"[data-testid=chapter-{HelpContent.AdministrationChapter}]"));

        authorization.SetRoles("admin");
        panel.WaitForAssertion(() => Assert.NotNull(panel.Find($"[data-testid=chapter-{HelpContent.AdministrationChapter}]")));
    }

    [Fact]
    public void GuideOpensTheRequestedTopic()
    {
        var page = Open<GuidePage>("guide?topic=passkeys");

        var topic = page.Find("[data-testid=topic-passkeys]");
        Assert.Contains("Passkey hinzufügen", topic.TextContent);
        Assert.Contains(page.FindAll("a"), a => a.GetAttribute("href") == "account/security");
    }

    [Fact]
    public void GuideSearchFindsTopicsAndSaysWhenThereIsNothing()
    {
        var page = Render<GuidePage>();

        page.Find("input[data-testid=guide-search]").Input("Schlüsselblatt");
        // Die Suche wartet 200 ms auf weitere Eingaben; erst danach verschwinden die anderen Themen.
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=topic-passkeys]")));
        Assert.NotNull(page.Find("[data-testid=topic-notfallpaket]"));

        page.Find("input[data-testid=guide-search]").Input("Quxbazfoo");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=guide-no-hits]")));
    }

    [Fact]
    public void EnglishPagesUseEnglishContent()
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en");
        try
        {
            AddAuthorization();
            var panel = Render<HelpPanel>();
            Open<TutorialPage>("tutorial?chapter=notfallzugang");
            panel.WaitForAssertion(() => Assert.Equal("Emergency access", panel.Find("[data-testid=chapter-title]").TextContent));
        }
        finally
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
        }
    }

    /// <summary>In der unteren, immer sichtbaren Leiste: Einstellungen, darunter „Hilfe“ mit Tutorial und Anleitung, dann „Konto“, wie in myDocs.</summary>
    [Fact]
    public void HelpLinksSitDirectlyAboveAccount()
    {
        Services.AddSingleton(new SessionService(new AuthClient(new HttpClient()), new ReferenceMyLifeCrypto(), new WebAuthnService(JSInterop.JSRuntime)));
        Services.AddSingleton<CultureService>();
        AddAuthorization().SetAuthorized("anna@example.org");

        var layout = Render<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(_ => { })));

        var bottom = layout.Find(".mylife-nav-account");
        var items = bottom.QuerySelectorAll("[data-testid]").Select(e => e.GetAttribute("data-testid")).ToList();
        Assert.Equal(["nav-admin", "nav-help", "nav-tutorial", "nav-guide", "nav-not-in-vault", "nav-account", "nav-reminders"], items.Take(7));
        Assert.Empty(layout.Find(".mylife-nav-main").QuerySelectorAll("[data-testid=nav-admin], [data-testid=nav-help], [data-testid=nav-guide], [data-testid=nav-mydocs]"));
        Assert.Equal("guide", layout.Find("[data-testid=nav-guide]").GetAttribute("href"));
        Assert.Equal("admin", layout.Find("[data-testid=nav-admin]").GetAttribute("href"));
        Assert.Equal("Einstellungen", layout.Find("[data-testid=nav-admin]").TextContent.Trim());
        Assert.Equal("myDocs", layout.Find("[data-testid=nav-account] [data-testid=nav-mydocs]").TextContent.Trim());
        Assert.Contains("Kontakte & Firmen", layout.Find(".mylife-nav-main").TextContent, StringComparison.Ordinal);
    }

    /// <summary>Bereiche im Menü nach Namen, in jeder Sprache (Entscheidung 155); „Über mich“ steht unter U.</summary>
    [Theory]
    [InlineData("de", "Ablageorte")]
    [InlineData("en", "About me")]
    public void AreasInTheMenuAreSortedByName(string culture, string first)
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
        Services.AddSingleton(new SessionService(new AuthClient(new HttpClient()), new ReferenceMyLifeCrypto(), new WebAuthnService(JSInterop.JSRuntime)));
        Services.AddSingleton<CultureService>();
        AddAuthorization().SetAuthorized("anna@example.org");
        var count = ObjectCatalog.Areas.Count(a => a.IsAvailable);

        var layout = Render<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(_ => { })));

        var names = layout.FindAll("a[href^='area/'], a[href='checklist']").Select(a => a.TextContent.Trim()).ToList();

        Assert.Equal(count, names.Count);
        Assert.Equal(names.Order(StringComparer.Create(CultureInfo.GetCultureInfo(culture), ignoreCase: true)), names);
        Assert.Equal(first, names[0]);
    }

    /// <summary>„Konto“ in der Seitenleiste endet mit „Abmelden“; das führt zur Anmeldeseite.</summary>
    [Fact]
    public async Task TheAccountGroupEndsWithLogout()
    {
        // Ohne Server schlägt die Abmeldung beim Server fehl; die Schlüssel sind dann trotzdem verworfen.
        var http = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:9/") };
        Services.AddSingleton(new SessionService(new AuthClient(http), new ReferenceMyLifeCrypto(), new WebAuthnService(JSInterop.JSRuntime)));
        Services.AddSingleton<CultureService>();
        AddAuthorization().SetAuthorized("anna@example.org");
        var navigation = Services.GetRequiredService<NavigationManager>();

        var layout = Render<MainLayout>(p => p.Add(x => x.Body, (RenderFragment)(_ => { })));
        await layout.Find("[data-testid=nav-account] button").ClickAsync(new());

        var logout = layout.Find("[data-testid=nav-account] [data-testid=nav-logout]");
        Assert.Equal("Abmelden", logout.TextContent.Trim());
        await logout.ClickAsync(new());
        layout.WaitForAssertion(() => Assert.EndsWith("/login", navigation.Uri, StringComparison.Ordinal), TimeSpan.FromSeconds(10));
    }

    /// <summary>Parameter aus der Adresse kommen in bUnit nur über den NavigationManager.</summary>
    private IRenderedComponent<TPage> Open<TPage>(string uri)
        where TPage : IComponent
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(uri);
        return Render<TPage>();
    }

    [GeneratedRegex("""<(?:WindowHelp|HelpDialogTitle)[^\n]* Topics="(@\([^\n]*\)|[^"]*)" />""")]
    private static partial Regex WindowHelpTopics();

    [GeneratedRegex("\"[^\"]*\"")]
    private static partial Regex Quoted();

    [GeneratedRegex("[a-z0-9-]+")]
    private static partial Regex TopicList();

    [GeneratedRegex("[äöüÄÖÜß]")]
    private static partial Regex Umlaut();

    [GeneratedRegex("""@page "([^"{]*)"(?=\s)""")]
    private static partial Regex Route();
}
