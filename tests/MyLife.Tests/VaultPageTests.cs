using System.Globalization;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using MyCommon.Ui;
using MudBlazor;
using MyLife.Client.Export;
using MyLife.Client.Export.Pdf;
using MyLife.Client.Pages;
using MyLife.Client.Services;
using MyLife.Shared.Vault;
using MyLife.Tests.Server;

namespace MyLife.Tests;

/// <summary>Die Tresor-Seiten mit echtem Server und entsperrtem Tresor (Krypto über die .NET-Referenz).</summary>
public sealed class VaultPageTests : BunitContext, IClassFixture<ServerFixture>, IAsyncLifetime
{
    private readonly ServerFixture _server;
    private VaultBrowser _browser = null!;
    private readonly FakeMyDocs _myDocs = new();
    private Bunit.TestDoubles.BunitAuthorizationContext _auth = null!;
    private IRenderedComponent<MudBlazor.MudPopoverProvider> _popovers = null!;

    public VaultPageTests(ServerFixture server)
    {
        _server = server;
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de");
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices();
        Services.AddLocalization();
    }

    public async ValueTask InitializeAsync()
    {
        _browser = await VaultBrowser.OpenAsync(await AuthTestSupport.ForAsync(_server));
        Services.AddSingleton(_browser.Session);
        Services.AddSingleton(_browser.Api);
        Services.AddSingleton(_browser.Vault);
        Services.AddMyCommonUi();
        Services.AddSingleton<SchemaText>();
        Services.AddSingleton<VaultSearch>();
        Services.AddSingleton<PaymentOverview>();
        Services.AddSingleton<BrowserFiles>();
        Services.AddSingleton<IPdfCrypto, MyLife.Tests.Export.DotNetPdfCrypto>();
        Services.AddSingleton<EmergencyFolder>();
        Services.AddSingleton(new VaultExport(_browser.Api, _browser.Vault, _browser.Session, _browser.Crypto));
        Services.AddSingleton<MyLife.Crypto.IMyLifeCrypto>(_browser.Crypto);
        Services.AddSingleton<EmergencyPackage>();
        Services.AddSingleton(new ChecklistClient(_browser.Http));
        Services.AddSingleton<ChecklistService>();
        Services.AddSingleton<Completeness>();
        Services.AddSingleton(new ReminderClient(_browser.Http));
        Services.AddSingleton(sp => new ReminderSync(sp.GetRequiredService<ReminderClient>(), _browser.Vault));
        Services.AddSingleton(new EmergencyClient(_browser.Http));
        Services.AddSingleton(new AdminClient(_browser.Http));
        Services.AddSingleton(new AppInfoClient(_browser.Http));
        Services.AddSingleton(new MyDocsBridge(_browser.Api, _browser.Vault, _browser.Crypto, _browser.Session, () => _myDocs));
        _auth = AddAuthorization();
        // MudBlazor fragt beim Abbau von Popovern danach.
        Renderer.SetRendererInfo(new RendererInfo("WebAssembly", isInteractive: true));
        _popovers = Render<MudBlazor.MudPopoverProvider>();
    }

    [Fact]
    public async Task DashboardShowsAreasWithCountsAndMarksThemReviewed()
    {
        await _browser.Vault.CreateAsync("card", new VaultPayload { Title = "Visa", Fields = { ["cardKind"] = "visa", ["last4"] = "4242" } });

        var page = Render<Home>();

        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=area-tile-2]")));
        Assert.Equal(15, page.FindAll("[data-testid^=area-tile-]").Count);
        Assert.Contains("Kreditkarten", page.Find("[data-testid=area-tile-2]").TextContent, StringComparison.Ordinal);
        Assert.Contains("Checkliste", page.Find("[data-testid=area-tile-12]").TextContent, StringComparison.Ordinal);

        page.ClickWhenReady("[data-testid=area-reviewed-2]");
        page.WaitForAssertion(() => Assert.Contains("Zuletzt geprüft am", page.Find("[data-testid=area-tile-2]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ThePackagePageCreatesTheFileAndShowsTheKeySheetOnce()
    {
        await _browser.Vault.CreateAsync("card", new VaultPayload { Title = "Paketkarte", Fields = { ["cardKind"] = "visa", ["last4"] = "4242" } });
        var save = JSInterop.SetupVoid("myLife.downloadBytes", _ => true);
        save.SetVoidResult();

        var page = Render<PackagePage>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=package-create]")));
        Assert.Contains("Dokumente einschließen", page.Markup, StringComparison.Ordinal);
        page.ClickWhenReady("[data-testid=package-create]");

        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=package-key-sheet]")), TimeSpan.FromSeconds(10));
        Assert.Equal(24, page.FindAll("[data-testid=package-words] .mylife-recovery-word").Count);
        Assert.Contains("myLife-Notfallpaket", page.Find("[data-testid=package-done]").TextContent, StringComparison.Ordinal);
        var saved = Assert.Single(save.Invocations);
        Assert.Equal("text/html", saved.Arguments[2]);
    }

    [Fact]
    public async Task TheRemindersPageSavesTheSettingsAndShowsWhatTheServerKnows()
    {
        var page = Render<RemindersPage>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=reminders-save]")));
        Assert.NotNull(page.Find("[data-testid=reminders-server]"));

        page.ChangeWhenReady("input[data-testid=reminders-review]", "3");
        page.ChangeWhenReady("input[data-testid=reminders-lead]", "90");
        page.ClickWhenReady("[data-testid=reminders-save]");

        var api = Services.GetRequiredService<ReminderClient>();
        await page.WaitForAssertionAsync(async () => Assert.Equal(new MyLife.Shared.Reminders.ReminderSettingsDto(3, 90, true), (await api.GetAsync(Xunit.TestContext.Current.CancellationToken)).Settings));
        await api.SaveSettingsAsync(MyLife.Shared.Reminders.ReminderSettingsDto.Default, Xunit.TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task TheChecklistAdoptsTheTemplateListsLinkedEntriesAndTicksOff()
    {
        await _browser.Vault.CreateAsync("contract", new VaultPayload
        {
            Title = "Fitnessstudio", Wish = "cancel", Fields = { ["contractKind"] = "gym", ["provider"] = "Fit" },
        });

        var page = Render<ChecklistPage>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=checklist-adopt]")));
        page.ClickWhenReady("[data-testid=checklist-adopt]");
        page.WaitForAssertion(() => Assert.Equal(MyLife.Shared.Checklist.ChecklistTemplate.Tasks.Count, page.FindAll("[data-testid=checklist-task]").Count),
            TimeSpan.FromSeconds(10));
        Assert.Contains("Erste 24 Stunden", page.Markup, StringComparison.Ordinal);

        // „Verträge kündigen“ listet den Vertrag mit dem Wunsch „kündigen“ auf.
        var cancel = page.FindAll("[data-testid=checklist-task]").Single(t => t.TextContent.Contains("Verträge kündigen", StringComparison.Ordinal));
        Assert.Contains("Fitnessstudio", cancel.TextContent, StringComparison.Ordinal);
        Assert.Contains("mit dem Wunsch „kündigen“", cancel.TextContent, StringComparison.Ordinal);

        page.FindAll("input[data-testid=checklist-tick]")[0].Change(true);
        page.WaitForAssertion(() => Assert.Single(page.FindAll("[data-testid=checklist-done-by]")));
        var progress = await Services.GetRequiredService<ChecklistClient>().GetAsync(_browser.Session.Session!.UserId, Xunit.TestContext.Current.CancellationToken);
        Assert.Single(progress);
        await Services.GetRequiredService<ChecklistClient>().UndoneAsync(_browser.Session.Session!.UserId, progress[0].TaskId, Xunit.TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task CompletenessShowsGapsAndSuggestsTypicalEntries()
    {
        var item = await _browser.Vault.CreateAsync("legalDocument", new VaultPayload { Title = "Testament Lücke", Fields = { ["documentKind"] = "will" } });

        var home = Render<Home>();
        home.WaitForAssertion(() => Assert.Contains("Vollständigkeit:", home.Find("[data-testid=completeness]").TextContent, StringComparison.Ordinal));
        Assert.NotNull(home.Find("[data-testid=area-completeness-6]"));

        var area = Render<AreaPage>(p => p.Add(x => x.Number, 6));
        area.WaitForAssertion(() => Assert.NotNull(area.Find("[data-testid=area-completeness]")));
        Assert.Contains(area.FindAll("[data-testid=area-typical]"), b => b.TextContent.Contains("Patientenverfügung", StringComparison.Ordinal));
        Assert.NotEmpty(area.FindAll("[data-testid=object-gaps]"));

        var page = Render<ObjectPage>(p => p.Add(x => x.Id, item.Id));
        page.WaitForAssertion(() => Assert.Contains("Ablageort des Originals", page.Find("[data-testid=object-missing]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheProfilePageSavesNameAndPictureEncryptedInTheVault()
    {
        var page = Render<ProfilePage>();
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=profile-save]")));
        Assert.Empty(page.FindAll("[data-testid=profile-picture-input]"));

        page.ClickWhenReady("[data-testid=profile-save]");
        page.WaitForAssertion(() => Assert.Contains("Pflichtfeld", page.Markup, StringComparison.Ordinal));

        page.ChangeWhenReady("input[data-testid=profile-last-name]", "Muster");
        page.ChangeWhenReady("input[data-testid=profile-first-name]", "Erika");
        page.ClickWhenReady("[data-testid=profile-save]");
        page.WaitForAssertion(() => Assert.NotNull(page.Find("[data-testid=profile-picture-input]")));

        var profile = Assert.Single(_browser.Vault.Current, i => i.Type.Key == "profile");
        Assert.Equal("Erika Muster", profile.Title);
        Assert.Equal(0, profile.Area);
        Assert.Equal("Muster", profile.Payload.Get("lastName"));

        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        page.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
            .UploadFiles(InputFileContent.CreateFromBinary(png, "ich.png", contentType: "image/png"));
        await page.WaitForAssertionAsync(() => Assert.Single(_browser.Vault.FilesOf(profile.Id), f => !f.IsDeleted), TimeSpan.FromSeconds(10));
        var picture = _browser.Vault.FilesOf(profile.Id).Single(f => !f.IsDeleted);
        Assert.Equal(png, await _browser.Vault.DownloadAsync(picture));

        page.FindComponent<Microsoft.AspNetCore.Components.Forms.InputFile>()
            .UploadFiles(InputFileContent.CreateFromBinary(png, "neu.png", contentType: "image/png"));
        await page.WaitForAssertionAsync(() => Assert.True(picture.IsDeleted), TimeSpan.FromSeconds(10));
        Assert.Equal("neu.png", _browser.Vault.FilesOf(profile.Id).Single(f => !f.IsDeleted).Metadata.FileName);

        // Ein zweites Datenblatt lässt sich nicht über „Neuer Eintrag“ anlegen.
        var navigation = Services.GetRequiredService<NavigationManager>();
        Render<ObjectPage>(p => p.Add(x => x.TypeKey, "profile"));
        Assert.EndsWith("/account/profile", navigation.Uri, StringComparison.Ordinal);
        Assert.DoesNotContain(ObjectCatalog.TypesIn(0).Where(t => !t.Singleton), t => t.Key == "profile");
    }

    /// <summary>Ist im eigenen Datenblatt ein Bild hinterlegt, zeigt die Kopfzeile es statt des Kontosymbols.</summary>
    [Fact]
    public async Task TheAppBarShowsTheProfilePicture()
    {
        // Die Testklasse teilt sich einen Tresor; ein Datenblatt aus einem anderen Test kommt vorher weg.
        await _browser.Vault.EnsureLoadedAsync();
        foreach (var existing in _browser.Vault.Current.Where(i => i.Type.Key == "profile").ToList())
        {
            await _browser.Vault.DeleteAsync(existing.Id);
        }

        JSInterop.Setup<string>("myLife.createObjectUrl", _ => true).SetResult("blob:profilbild");
        _auth.SetAuthorized("anna@example.org");
        var menu = Render<MyLife.Client.Components.UserMenu>();
        menu.WaitForAssertion(() => Assert.NotNull(menu.Find("[data-testid=user-menu] button")));
        Assert.Empty(menu.FindAll("[data-testid=user-menu-picture]"));

        // Ohne Bild öffnet das Kontosymbol dasselbe Menü; ein zweiter Klick schließt es wieder.
        await menu.Find("[data-testid=user-menu-icon]").ClickAsync(new());
        _popovers.WaitForAssertion(() => Assert.Equal(3, _popovers.FindAll(".mud-menu-item").Count));
        await menu.Find("[data-testid=user-menu-icon]").ClickAsync(new());
        _popovers.WaitForAssertion(() => Assert.Empty(_popovers.FindAll(".mud-menu-item")));

        var profile = await _browser.Vault.CreateAsync("profile", new VaultPayload { Title = "Erika Muster", Fields = { ["lastName"] = "Muster" } });
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3];
        var picture = await _browser.Vault.UploadAsync(profile.Id, new MemoryStream(png),
            new DocumentMetadata { Label = "Bild", FileName = "ich.png", ContentType = "image/png", Size = png.Length });
        menu.WaitForAssertion(() => Assert.Equal("blob:profilbild", menu.Find("[data-testid=user-menu-picture] img").GetAttribute("src")), TimeSpan.FromSeconds(10));

        // Ein Klick auf das Bild öffnet das Konto-Menü: Details, Sicherheit, Abmelden.
        await menu.Find("[data-testid=user-menu-picture]").ClickAsync(new());
        _popovers.WaitForAssertion(() => Assert.Equal(["Details", "Sicherheit", "Abmelden"],
            _popovers.FindAll(".mud-menu-item").Select(i => i.TextContent.Trim()).ToArray()));

        await _browser.Vault.DeleteFileAsync(picture);
        menu.WaitForAssertion(() => Assert.Empty(menu.FindAll("[data-testid=user-menu-picture]")), TimeSpan.FromSeconds(10));
        await _browser.Vault.DeleteAsync(profile.Id);
    }

    [Fact]
    public void ATypicalEntryOpensTheFormWithThePresetValue()
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo("object/new/legalDocument?field=documentKind&value=livingWill");
        var page = Render<ObjectPage>(p => p.Add(x => x.TypeKey, "legalDocument"));
        page.WaitForAssertion(() => Assert.Equal("Patientenverfügung", page.Find("input[data-testid=object-title]").GetAttribute("value")));
    }

    /// <summary>Duplizieren (Entscheidung 157): „Neu“ mit allen Angaben; die Kopie gehört nicht zu myDocs und ist nicht geprüft.</summary>
    [Fact]
    public async Task DuplicatingOpensNewWithAllDetails()
    {
        var registrar = await _browser.Vault.CreateAsync("company", new VaultPayload { Title = "Registrar GmbH" });
        var payload = new VaultPayload
        {
            Title = "kopie-vorlage.de", Notes = "Notiz", ExpiresOn = new DateOnly(2027, 5, 1), ReviewedOn = new DateOnly(2026, 1, 1), Wish = "cancel",
            MyDocs = new MyDocsLink { Id = Guid.NewGuid(), SyncedAt = DateTimeOffset.UtcNow },
            Fields = { ["domainName"] = "kopie-vorlage.de", ["customerNumber"] = "K-1", ["contractNumber"] = "A-1" },
        };
        payload.SetLocation("registrar", registrar.Id, registrar.Title);
        var source = await _browser.Vault.CreateAsync("domain", payload, ObjectStatus.Ended);
        var navigation = Services.GetRequiredService<NavigationManager>();

        var original = Render<ObjectPage>(p => p.Add(x => x.Id, source.Id));
        original.WaitForAssertion(() => Assert.NotNull(original.Find("[data-testid=duplicate]")));
        var target = original.Find("[data-testid=duplicate]").GetAttribute("href")!;
        Assert.Equal($"object/new/domain?copy={source.Id}", target);

        navigation.NavigateTo(target);
        var page = Render<ObjectPage>(p => p.Add(x => x.TypeKey, "domain"));
        page.WaitForAssertion(() => Assert.Contains("kopie-vorlage.de", page.Find("[data-testid=copy-of]").TextContent, StringComparison.Ordinal));
        Assert.Equal("Registrar GmbH", page.Find("input[data-testid=field-registrar]").GetAttribute("value"));
        Assert.Equal("A-1", page.Find("input[data-testid=field-contractNumber]").GetAttribute("value"));
        page.ChangeWhenReady("input[data-testid=object-title]", "kopie-neu.de");
        page.ClickWhenReady("[data-testid=save]");

        await page.WaitForAssertionAsync(() => Assert.Contains(_browser.Vault.Current, i => i.Title == "kopie-neu.de"), TimeSpan.FromSeconds(10));
        var copy = _browser.Vault.Current.Single(i => i.Title == "kopie-neu.de");
        Assert.Equal((ObjectStatus.Active, "Notiz", "cancel", new DateOnly(2027, 5, 1)), (copy.Status, copy.Payload.Notes, copy.Payload.Wish, copy.Payload.ExpiresOn));
        Assert.Equal((registrar.Id, "K-1"), (copy.Payload.Locations["registrar"], copy.Payload.Get("customerNumber")));
        Assert.Null(copy.Payload.MyDocs);
        Assert.Null(copy.Payload.ReviewedOn);
        Assert.Equal("kopie-vorlage.de", _browser.Vault.Find(source.Id)!.Title);
        Assert.NotNull(_browser.Vault.Find(source.Id)!.Payload.MyDocs);
    }

    /// <summary>„Verknüpfungen“ (159): eingehende Verweise und von Hand gesetzte, beendete auf Wunsch, „Neu“ mit eingetragener Firma.</summary>
    [Fact]
    public async Task TheLinkedEntriesAreShownAndANewOneStartsWithTheLink()
    {
        var company = await _browser.Vault.CreateAsync("company", new VaultPayload { Title = "Verknüpfte Firma" });
        async Task<VaultItem> Domain(string title, ObjectStatus status)
        {
            var payload = new VaultPayload { Title = title, Fields = { ["domainName"] = title } };
            payload.SetLocation("registrar", company.Id, company.Title);
            return await _browser.Vault.CreateAsync("domain", payload, status);
        }

        var domain = await Domain("verknuepft.example", ObjectStatus.Active);
        await Domain("verknuepft-alt.example", ObjectStatus.Ended);
        await _browser.Vault.CreateAsync("otherWish", new VaultPayload { Title = "Wunsch dazu", Fields = { ["wishText"] = "x" }, Links = [company.Id] });

        var page = Render<ObjectPage>(p => p.Add(x => x.Id, company.Id));
        page.WaitForAssertion(() => Assert.Equal(["Domain (1)", "Sonstiger Wunsch (1)"], page.FindAll("[data-testid=linked-group]").Select(g => g.TextContent.Trim())));
        var rows = page.FindAll("[data-testid=linked-row]");
        Assert.Equal($"object/{domain.Id}", rows[0].QuerySelector("a")!.GetAttribute("href"));
        Assert.Contains("Registrar", rows[0].TextContent, StringComparison.Ordinal);
        Assert.Contains("Verknüpft mit", rows[1].TextContent, StringComparison.Ordinal);
        page.Find("[data-testid=linked-toggle-ended]").Click();
        page.WaitForAssertion(() => Assert.Equal("Domain (2)", page.Find("[data-testid=linked-group]").TextContent.Trim()));

        Services.GetRequiredService<NavigationManager>().NavigateTo($"object/new/domain?link=registrar&to={company.Id}");
        var form = Render<ObjectPage>(p => p.Add(x => x.TypeKey, "domain"));
        form.WaitForAssertion(() => Assert.Equal("Verknüpfte Firma", form.Find("input[data-testid=field-registrar]").GetAttribute("value")));
    }

    /// <summary>Auswahl aus Einträgen (158): Das Zwei-Faktor-Gerät kommt aus den Geräten, der Name folgt einer Umbenennung.</summary>
    [Fact]
    public async Task ADeviceIsChosenFromTheEntriesAndFollowsARename()
    {
        var phone = await _browser.Vault.CreateAsync("device", new VaultPayload { Title = "Zweitfaktor-Handy", Fields = { ["deviceKind"] = "smartphone", ["deviceName"] = "Handy" } });
        var popover = _popovers;
        var page = Render<ObjectPage>(p => p.Add(x => x.TypeKey, "onlineAccount"));
        page.WaitForElement("input[data-testid=field-twoFactorDevice]").Input("Zweitfaktor");
        popover.WaitForAssertion(() => Assert.Single(popover.FindAll(".mud-list-item")));
        Assert.StartsWith("Zweitfaktor-Handy", popover.Find(".mud-list-item").TextContent.Trim(), StringComparison.Ordinal);

        var payload = new VaultPayload { Title = "Mailkonto Zweitfaktor", Fields = { ["onlineAccountKind"] = "email", ["service"] = "Mail" } };
        payload.SetLocation("twoFactorDevice", phone.Id, phone.Title);
        var account = await _browser.Vault.CreateAsync("onlineAccount", payload);
        var renamed = phone.Payload.Clone();
        renamed.Title = "Neues Handy";
        await _browser.Vault.UpdateAsync(phone, renamed, phone.Status);
        Assert.Equal("Neues Handy", _browser.Vault.Find(account.Id)!.Payload.Get("twoFactorDevice"));
    }

    [Fact]
    public void NewObjectFormIsBuiltFromTheSchemaAndSaves()
    {
        var page = Render<ObjectPage>(p => p.Add(x => x.TypeKey, "bankAccount"));

        page.WaitForAssertion(() => Assert.NotNull(page.Find("input[data-testid=object-title]")));
        Assert.NotNull(page.Find("input[data-testid=field-bank]"));
        Assert.NotNull(page.Find("input[data-testid=field-iban]"));
        Assert.Equal("Bankkonto", page.Find("input[data-testid=object-title]").GetAttribute("value"));

        page.ChangeWhenReady("input[data-testid=field-iban]", "DE00 1234");
        page.ClickWhenReady("[data-testid=save]");
        page.WaitForAssertion(() => Assert.Contains("Keine gültige IBAN", page.Markup, StringComparison.Ordinal));
        Assert.Contains("Pflichtfeld", page.Markup, StringComparison.Ordinal);

        page.ChangeWhenReady("input[data-testid=object-title]", "Girokonto Testbank");
        // Die Bank ist ein Firmenfeld (myDocs 284): freier Text wird beim Verlassen übernommen.
        page.Find("input[data-testid=field-bank]").Input("Testbank");
        page.Find("input[data-testid=field-bank]").Blur();
        page.ChangeWhenReady("input[data-testid=field-iban]", "de89 3704 0044 0532 0130 00");
        page.ClickWhenReady("[data-testid=save]");

        var navigation = Services.GetRequiredService<NavigationManager>();
        page.WaitForAssertion(() => Assert.Contains("/object/", navigation.Uri, StringComparison.Ordinal));
        var created = _browser.Vault.Current.Single(i => i.Title == "Girokonto Testbank");
        Assert.Equal("DE89370400440532013000", created.Payload.Get("iban"));
        Assert.EndsWith($"/object/{created.Id}", navigation.Uri, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DatasheetShowsFieldsAndLinksInBothDirections()
    {
        var house = await _browser.Vault.CreateAsync("property", new VaultPayload { Title = "Haus am See", Fields = { ["propertyKind"] = "house", ["address"] = "Seeweg 1" } });
        var loan = await _browser.Vault.CreateAsync("loan", new VaultPayload
        {
            Title = "Baufinanzierung", Fields = { ["loanDirection"] = "iOwe", ["counterparty"] = "Bausparkasse", ["collateral"] = house.Id.ToString(), ["interestRate"] = "3.15" },
        });

        var loanPage = Render<ObjectPage>(p => p.Add(x => x.Id, loan.Id));
        loanPage.WaitForAssertion(() => Assert.Equal("Baufinanzierung", loanPage.Find("[data-testid=object-heading]").TextContent));
        var sheet = loanPage.Find("[data-testid=datasheet]").TextContent;
        Assert.Contains("Ich schulde", sheet, StringComparison.Ordinal);
        Assert.Contains("3,15 %", sheet, StringComparison.Ordinal);
        Assert.Contains("Haus am See", sheet, StringComparison.Ordinal);

        var housePage = Render<ObjectPage>(p => p.Add(x => x.Id, house.Id));
        housePage.WaitForAssertion(() => Assert.Contains("Baufinanzierung", housePage.Find("[data-testid=datasheet]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task StoragePlacesComeFromTheLocationTableAndFollowARename()
    {
        var safe = await _browser.Vault.CreateAsync(ObjectCatalog.LocationType, new VaultPayload { Title = "Ordner Arbeitszimmer" });
        var payload = new VaultPayload { Title = "Testament", Fields = { ["documentKind"] = "will" } };
        payload.SetLocation(VaultPayload.OriginalLocationKey, safe.Id, safe.Title);
        var will = await _browser.Vault.CreateAsync("legalDocument", payload);
        var legacy = await _browser.Vault.CreateAsync("legalDocument", new VaultPayload
        {
            Title = "Geburtsurkunde", Fields = { ["documentKind"] = "birth" }, OriginalLocation = "Schuhkarton",
        });

        // Datenblatt: Name mit Verweis; der Ablageort zeigt, wer ihn nutzt.
        var willPage = Render<ObjectPage>(p => p.Add(x => x.Id, will.Id));
        willPage.WaitForAssertion(() => Assert.Contains("Ordner Arbeitszimmer", willPage.Find("[data-testid=datasheet]").TextContent, StringComparison.Ordinal));
        Assert.Contains(willPage.FindAll("[data-testid=datasheet] a"), a => a.GetAttribute("href") == $"object/{safe.Id}");
        var safePage = Render<ObjectPage>(p => p.Add(x => x.Id, safe.Id));
        safePage.WaitForAssertion(() => Assert.Contains("Testament", safePage.Find("[data-testid=datasheet]").TextContent, StringComparison.Ordinal));

        // Alter Freitext bleibt sichtbar, bis er durch eine Auswahl ersetzt ist.
        var legacyPage = Render<ObjectPage>(p => p.Add(x => x.Id, legacy.Id));
        legacyPage.WaitForAssertion(() => Assert.Contains("Schuhkarton", legacyPage.Find("[data-testid=datasheet]").TextContent, StringComparison.Ordinal));
        legacyPage.ClickWhenReady("[data-testid=edit]");
        legacyPage.WaitForAssertion(() => Assert.Contains("Bisher als Freitext: „Schuhkarton“", legacyPage.Markup, StringComparison.Ordinal));
        Assert.NotNull(legacyPage.Find("[data-testid=location-new-originalLocation]"));

        // Umbenennen zieht den Namen in jedem Eintrag nach, der den Ablageort gewählt hat.
        var renamed = safe.Payload.Clone();
        renamed.Title = "Hängeregister Arbeitszimmer";
        await _browser.Vault.UpdateAsync(safe, renamed, safe.Status);
        Assert.Equal("Hängeregister Arbeitszimmer", _browser.Vault.Find(will.Id)!.Payload.OriginalLocation);
        Assert.Equal("Schuhkarton", _browser.Vault.Find(legacy.Id)!.Payload.OriginalLocation);
    }

    [Fact]
    public async Task AreaListAndSearchShowEntries()
    {
        await _browser.Vault.CreateAsync("domain", new VaultPayload { Title = "familie-beispiel.de", Fields = { ["domainName"] = "familie-beispiel.de", ["registrar"] = "INWX" } });

        var area = Render<AreaPage>(p => p.Add(x => x.Number, 8));
        area.WaitForAssertion(() => Assert.Contains("familie-beispiel.de", area.Find("[data-testid=objects-table]").TextContent, StringComparison.Ordinal));
        Assert.NotNull(area.Find("[data-testid=select-mode]"));

        var search = Render<Search>();
        search.WaitForAssertion(() => Assert.NotNull(search.Find("input[data-testid=search-input]")));
        search.Find("input[data-testid=search-input]").Input("inwx");
        search.WaitForAssertion(() => Assert.Contains("familie-beispiel.de", search.Find("[data-testid=search-results]").TextContent, StringComparison.Ordinal));
    }

    /// <summary>Listen wie in myDocs (153): Aktuell, Archiv und Papierkorb eines Bereichs, Filter, Mehrfachaktionen nur für Sichtbares.</summary>
    [Fact]
    public async Task AreaListSwitchesBetweenCurrentArchiveAndTrash()
    {
        await _browser.Vault.CreateAsync("domain", new VaultPayload { Title = "aktuell-eins.de", Fields = { ["domainName"] = "aktuell-eins.de", ["registrar"] = "Netcup" } });
        await _browser.Vault.CreateAsync("domain", new VaultPayload { Title = "aktuell-zwei.de", Fields = { ["domainName"] = "aktuell-zwei.de" } });
        var ended = await _browser.Vault.CreateAsync("domain", new VaultPayload { Title = "beendet.de", Fields = { ["domainName"] = "beendet.de" } });
        await _browser.Vault.UpdateAsync(ended, ended.Payload.Clone(), ObjectStatus.Ended);
        var deleted = await _browser.Vault.CreateAsync("domain", new VaultPayload { Title = "geloescht.de", Fields = { ["domainName"] = "geloescht.de" } });
        await _browser.Vault.DeleteAsync(deleted.Id);
        var other = await _browser.Vault.CreateAsync("otherWish", new VaultPayload { Title = "Anderer Bereich", Fields = { ["wishText"] = "x" } });
        await _browser.Vault.DeleteAsync(other.Id);

        var area = Render<AreaPage>(p => p.Add(x => x.Number, 8));
        string Table(string id) => area.Find($"[data-testid={id}]").TextContent;
        area.WaitForAssertion(() => Assert.Contains("aktuell-eins.de", Table("objects-table"), StringComparison.Ordinal));
        Assert.DoesNotContain("beendet.de", Table("objects-table"), StringComparison.Ordinal);

        // Alles ankreuzen, dann filtern: Nur die sichtbare Zeile ist gemeint.
        area.ChangeWhenReady("input[data-testid=select-mode]", true);
        area.ChangeWhenReady("[data-testid=objects-table] thead input[type=checkbox]", true);
        area.WaitForAssertion(() => Assert.NotNull(area.Find("[data-testid=end-selected]")));
        area.Find("input[data-testid=area-filter]").Input("netcup");
        area.WaitForAssertion(() => Assert.DoesNotContain("aktuell-zwei.de", Table("objects-table"), StringComparison.Ordinal));
        Assert.Contains("1 ausgewählt", area.Find("[data-testid=selection-bar]").TextContent, StringComparison.Ordinal);
        area.ClickWhenReady("[data-testid=end-selected]");
        area.WaitForAssertion(() => Assert.Equal(ObjectStatus.Ended, _browser.Vault.Current.Single(i => i.Title == "aktuell-eins.de").Status));
        Assert.Equal(ObjectStatus.Active, _browser.Vault.Current.Single(i => i.Title == "aktuell-zwei.de").Status);

        area.Find("input[data-testid=area-filter]").Input(string.Empty);
        area.Find("[data-testid=list-view-archive]").Click();
        area.WaitForAssertion(() => Assert.Contains("beendet.de", Table("objects-table"), StringComparison.Ordinal));
        Assert.DoesNotContain("aktuell-zwei.de", Table("objects-table"), StringComparison.Ordinal);

        area.Find("[data-testid=list-view-trash]").Click();
        area.WaitForAssertion(() => Assert.Contains("geloescht.de", Table("trash-table"), StringComparison.Ordinal));
        Assert.DoesNotContain("Anderer Bereich", Table("trash-table"), StringComparison.Ordinal);
        area.Find("[data-testid=restore]").Click();
        area.WaitForAssertion(() => Assert.False(_browser.Vault.Find(deleted.Id)!.IsDeleted));

        // Ein anderer Bereich beginnt wieder bei „Aktuell“.
        area.Find("[data-testid=list-view-trash]").Click();
        area.Render(p => p.Add(x => x.Number, 7));
        area.WaitForAssertion(() => Assert.Empty(area.FindAll("[data-testid=trash-table]")));

        // Suche: alles samt Beendetem, nur das Archiv, nur der Papierkorb.
        await _browser.Vault.DeleteAsync(deleted.Id);
        var search = Services.GetRequiredService<VaultSearch>();
        Assert.Contains(search.Search("beendet.de"), h => h.Item.Id == ended.Id);
        Assert.Contains(search.Search("beendet.de", ListViews.Archive), h => h.Item.Id == ended.Id);
        Assert.DoesNotContain(search.Search("aktuell-zwei.de", ListViews.Archive), h => h.Item.Title == "aktuell-zwei.de");
        Assert.Contains(search.Search("geloescht.de", ListViews.Trash), h => h.Item.Id == deleted.Id);
        Assert.DoesNotContain(search.Search("geloescht.de"), h => h.Item.Id == deleted.Id);
    }

    /// <summary>Dokumente am Eintrag (153): Filter im Kopf und eigener Papierkorb, nur mit den Dokumenten dieses Eintrags.</summary>
    [Fact]
    public async Task DocumentsHaveFiltersAndTheirOwnTrash()
    {
        var item = await _browser.Vault.CreateAsync("otherWish", new VaultPayload { Title = "Mit Dokumenten", Fields = { ["wishText"] = "x" } });
        async Task<VaultFile> UploadAsync(string label)
        {
            using var content = new MemoryStream("Inhalt"u8.ToArray());
            await _browser.Vault.UploadAsync(item.Id, content, new DocumentMetadata { Label = label, FileName = label + ".txt", ContentType = "text/plain", Size = 6 }, null);
            return _browser.Vault.FilesOf(item.Id).Single(f => f.Metadata.Label == label);
        }

        await UploadAsync("Vertrag");
        await UploadAsync("Rechnung");
        await _browser.Vault.DeleteFileAsync(await UploadAsync("Entwurf"));

        var list = Render<MyLife.Client.Components.DocumentList>(p => p.Add(x => x.ObjectId, item.Id));
        Assert.DoesNotContain("Entwurf", list.Find("[data-testid=documents]").TextContent, StringComparison.Ordinal);
        list.Find("[data-testid=document-filter-toggle]").Click();
        list.Find("input[data-testid=document-filter-label]").Input("rech");
        list.WaitForAssertion(() => Assert.DoesNotContain("Vertrag", list.Find("[data-testid=documents]").TextContent, StringComparison.Ordinal));
        // Zugeklappt ist wieder alles da.
        list.Find("[data-testid=document-filter-toggle]").Click();
        list.WaitForAssertion(() => Assert.Contains("Vertrag", list.Find("[data-testid=documents]").TextContent, StringComparison.Ordinal));

        Assert.Empty(list.FindAll("[data-testid=list-view-archive]"));
        list.Find("[data-testid=list-view-trash]").Click();
        list.WaitForAssertion(() => Assert.Contains("Entwurf", list.Find("[data-testid=trash-table]").TextContent, StringComparison.Ordinal));
        list.Find("[data-testid=restore]").Click();
        list.WaitForAssertion(() => Assert.DoesNotContain(_browser.Vault.FilesOf(item.Id), f => f.IsDeleted));
        list.Find("[data-testid=list-view-current]").Click();
        list.WaitForAssertion(() => Assert.Contains("Entwurf", list.Find("[data-testid=documents]").TextContent, StringComparison.Ordinal));
    }

    /// <summary>Zahlungen (Entscheidung 142): Summen über alle Bereiche, je Bereich und die Liste, gruppiert oder flach.</summary>
    [Fact]
    public async Task PaymentsAreSummedOverAllAreasAndGroupedByArea()
    {
        var account = await _browser.Vault.CreateAsync("bankAccount", new VaultPayload { Title = "Girokonto Zahlungen", Fields = { ["bank"] = "Sparkasse" } });
        await _browser.Vault.CreateAsync("contract", new VaultPayload
        {
            Title = "Stromvertrag",
            Fields = { ["contractKind"] = "electricity", ["provider"] = "Stadtwerke", ["cost"] = "90", ["frequency"] = "monthly", ["paymentAccount"] = account.Id.ToString() },
        });
        await _browser.Vault.CreateAsync("insurance", new VaultPayload
        {
            Title = "Haftpflicht",
            Fields = { ["insuranceKind"] = "liability", ["insurer"] = "HUK", ["premium"] = "60", ["frequency"] = "yearly" },
        });
        await _browser.Vault.CreateAsync("loan", new VaultPayload
        {
            Title = "Darlehen an Bruder",
            Fields = { ["loanDirection"] = "owedToMe", ["counterparty"] = "Max", ["installment"] = "100", ["frequency"] = "monthly" },
        });

        var page = Render<PaymentsPage>();
        page.WaitForAssertion(() => Assert.Equal("1.140,00 €", page.Find("[data-testid=payments-yearly]").TextContent.Trim()));
        Assert.Equal("95,00 €", page.Find("[data-testid=payments-monthly]").TextContent.Trim());

        var areas = page.Find("[data-testid=payments-areas]").TextContent;
        Assert.Contains("Versicherungen", areas, StringComparison.Ordinal);
        Assert.Contains("Verträge & Abos", areas, StringComparison.Ordinal);
        Assert.DoesNotContain("Kredite", areas, StringComparison.Ordinal);

        var list = page.Find("[data-testid=payments-list]").TextContent;
        Assert.Contains("Stromvertrag", list, StringComparison.Ordinal);
        Assert.Contains("Girokonto Zahlungen", list, StringComparison.Ordinal);
        Assert.DoesNotContain("Darlehen an Bruder", list, StringComparison.Ordinal);
        Assert.Equal(["5,00 €", "90,00 €"], page.FindAll("[data-testid=payments-group-monthly]").Select(c => c.TextContent.Trim()));

        // Ohne Gruppierung keine Zwischensummen, dafür die Spalte „Bereich“.
        page.FindComponent<MudBlazor.MudSwitch<bool>>().Find("input").Change(false);
        page.WaitForAssertion(() => Assert.Empty(page.FindAll("[data-testid=payments-group-monthly]")));
        Assert.Contains(page.FindAll("[data-testid=payments-list] th"), th => th.TextContent.Trim() == "Bereich");

        page.FindAll("[data-testid=payments-list] tbody tr").First(r => r.TextContent.Contains("Stromvertrag", StringComparison.Ordinal)).Click();
        Assert.Matches("/object/[0-9a-f-]{36}$", Services.GetRequiredService<NavigationManager>().Uri);
    }

    [Fact]
    public async Task TrashListsDeletedEntriesAndRestoresThem()
    {
        var item = await _browser.Vault.CreateAsync("otherWish", new VaultPayload { Title = "Baum pflanzen", Fields = { ["wishText"] = "Eine Linde." } });
        await _browser.Vault.DeleteAsync(item.Id);

        var page = Render<MyLife.Client.Components.Admin.TrashPanel>();
        page.WaitForAssertion(() => Assert.Contains("Baum pflanzen", page.Find("[data-testid=trash-table]").TextContent, StringComparison.Ordinal));
        page.FindAll("[data-testid=restore]")[0].Click();
        page.WaitForAssertion(() => Assert.False(_browser.Vault.Find(item.Id)!.IsDeleted));
    }

    [Fact]
    public void PrintViewRendersSelectedAreas()
    {
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo("export/print?areas=2");

        var page = Render<PrintView>();

        page.WaitForAssertion(() => Assert.Contains("Notfallordner", page.Find("[data-testid=print-view]").TextContent, StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheLinkFromMyDocsConnectsShowsTheChangesAndAppliesThem()
    {
        var fake = _myDocs;
        var contract = Guid.NewGuid();
        fake.Export = FakeMyDocs.Empty(FakeMyDocs.Object(contract, "contract", "Stromvertrag aus myDocs", new() { ["contractKind"] = "electricity", ["provider"] = "Stadtwerke" }));
        var navigation = Services.GetRequiredService<NavigationManager>();
        navigation.NavigateTo($"mydocs#server={Uri.EscapeDataString(FakeMyDocs.Url)}&token={FakeMyDocs.Token}");

        var page = Render<MyDocsPage>();

        page.WaitForAssertion(() => Assert.Contains("mydocs.example.test", page.Find("[data-testid=mydocs-offer]").TextContent, StringComparison.Ordinal));
        Assert.Empty(page.FindAll("[data-testid=mydocs-foreign]"));
        Assert.DoesNotContain("token", navigation.Uri, StringComparison.Ordinal);
        page.ClickWhenReady("[data-testid=mydocs-accept]");
        page.WaitForAssertion(() => Assert.Contains(page.FindAll("[data-testid=mydocs-change]"), r => r.TextContent.Contains("Stromvertrag aus myDocs", StringComparison.Ordinal)));
        page.ClickWhenReady("[data-testid=mydocs-apply]");

        page.WaitForAssertion(() => Assert.NotEmpty(page.FindAll("[data-testid=mydocs-current]")));
        var item = _browser.Vault.Current.Single(i => i.Payload.MyDocs?.Id == contract);
        Assert.Single(fake.Confirmed);

        // Auf der Objektseite ist der Eintrag schreibgeschützt.
        var objectPage = Render<ObjectPage>(p => p.Add(x => x.Id, item.Id));
        objectPage.WaitForAssertion(() => Assert.NotEmpty(objectPage.FindAll("[data-testid=datasheet-mydocs]")));
        objectPage.ClickWhenReady("[data-testid=edit]");
        objectPage.WaitForAssertion(() => Assert.NotEmpty(objectPage.FindAll("[data-testid=form-managed]")));
    }
}
