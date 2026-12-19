using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using MyCommon.Ui;
using MyLife.Client.Components.Admin;
using MyLife.Client.Pages;
using MyLife.Client.Pages.Admin;
using MyLife.Client.Services;
using MyLife.Tests.Server;

namespace MyLife.Tests;

/// <summary>Einstellungen, Datenschutz und Kontolöschung mit echtem Server (angemeldet als Administrator).</summary>
public sealed class AdminPageTests : BunitContext, IClassFixture<ServerFixture>, IAsyncLifetime
{
    private readonly ServerFixture _server;
    private readonly Bunit.TestDoubles.BunitAuthorizationContext _authorization;

    public AdminPageTests(ServerFixture server)
    {
        _server = server;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
        _authorization = AddAuthorization().SetAuthorized("anna@example.org").SetRoles("admin");
    }

    public async ValueTask InitializeAsync()
    {
        var browser = await VaultBrowser.OpenAsync(await AuthTestSupport.ForAsync(_server));
        Services.AddSingleton(browser.Session);
        Services.AddSingleton(browser.Api);
        Services.AddSingleton(browser.Vault);
        Services.AddMyCommonUi();
        Services.AddSingleton<SchemaText>();
        Services.AddSingleton(new AdminClient(browser.Http));
        Services.AddSingleton(new FamilyClient(browser.Http));
        Render<MudBlazor.MudPopoverProvider>();
    }

    [Fact]
    public void SettingsPageValidatesAndSaves()
    {
        var page = Open("admin");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=settings-save]")));
        Assert.Contains("Allgemein", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Fristen", page.Markup, StringComparison.Ordinal);

        page.ChangeWhenReady("input[data-testid=setting-public-url]", "keine adresse");
        page.ClickWhenReady("[data-testid=settings-save]");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=settings-errors]")));
        Assert.Contains("Keine gültige Adresse", page.Markup, StringComparison.Ordinal);

        page.ChangeWhenReady("input[data-testid=setting-public-url]", "https://mylife.example.org");
        page.ClickWhenReady("[data-testid=settings-save]");
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=settings-errors]")));
    }

    /// <summary>Eine Seite mit Reitern wie in myDocs; ohne Administratorrecht nur das eigene Protokoll und der Papierkorb.</summary>
    [Fact]
    public void TheTabsDependOnTheRole()
    {
        Assert.Equal(["Allgemein", "E-Mail", "ntfy", "Fristen", "Datenschutz", "Sicherung", "Benutzer", "Protokoll", "Papierkorb", "System-Protokoll"], Tabs(Open("admin?tab=users")));

        _authorization.SetAuthorized("bea@example.org").SetRoles();
        Assert.Equal(["Protokoll", "Papierkorb"], Tabs(Open("admin?tab=users")));
    }

    /// <summary>Der Reiter aus der Adresse ist offen; „Speichern“ gibt es nur bei den Einstellungen der Instanz.</summary>
    [Fact]
    public void TheAddressOpensTheTab()
    {

        var page = Open("admin?tab=users");

        page.WaitForAssertion(() => Assert.Contains(AuthTestSupport.Email, page.Find("[data-testid=users-table]").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("[data-testid=settings-save]"));
    }

    [Theory]
    [InlineData("admin/settings", "general")]
    [InlineData("admin/users", "users")]
    [InlineData("admin/audit", "system")]
    [InlineData("account/audit", "audit")]
    [InlineData("trash", "trash")]
    public void OldAddressesLeadToTheirTab(string address, string tab)
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo(address);

        Render<AdminRedirect>();

        Assert.EndsWith($"/admin?tab={tab}", navigation.Uri, StringComparison.Ordinal);
    }

    /// <summary>Parameter aus der Adresse kommen in bUnit nur über den NavigationManager; die Rolle kommt wie in App.razor als Kaskade.</summary>
    private IRenderedComponent<AdminPage> Open(string address)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo(address);
        return Render<CascadingAuthenticationState>(p => p.AddChildContent<AdminPage>()).FindComponent<AdminPage>();
    }

    private static List<string> Tabs(IRenderedComponent<AdminPage> page) => [.. page.FindAll(".mud-tab").Select(t => t.TextContent.Trim())];

    [Fact]
    public void UsersPageListsAccountsWithoutActionsForOneself()
    {
        var page = Render<UsersPanel>();
        page.WaitForAssertion(() => Assert.Contains(AuthTestSupport.Email, page.Find("[data-testid=users-table]").TextContent, StringComparison.Ordinal));
        Assert.Contains("(du)", page.Markup, StringComparison.Ordinal);
        Assert.Contains("Administrator", page.Markup, StringComparison.Ordinal);
        Assert.Empty(page.FindAll($"[data-testid='user-actions-{AuthTestSupport.Email}']"));
    }

    [Fact]
    public void PrivacyPageShowsTheDefaultText()
    {
        var page = Render<Privacy>();
        page.WaitForAssertion(() => Assert.Contains("Was gespeichert wird", page.Find("[data-testid=privacy-text]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public void DeletionPageRejectsUnknownLinks()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("account/delete#unbekannt");
        var page = Render<ConfirmDeletion>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=deletion-invalid]")));
    }
}
