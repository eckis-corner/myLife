using MyCommon.Catalog;
using MyLife.Shared.Vault;

namespace MyLife.Client.Services;

/// <summary>Verknüpfungen aus Sicht des Ziels (Entscheidung 159): über welche Felder ein Eintrag hierher verweist und welche Arten es können.</summary>
public static class EntryLinks
{
    /// <summary>Felder des Katalogs, über die <paramref name="item"/> auf <paramref name="target"/> verweist; ausgeblendete zählen nicht.</summary>
    public static IReadOnlyList<FieldDefinition> Between(VaultItem item, Guid target)
    {
        ArgumentNullException.ThrowIfNull(item);
        return [.. item.Type.Fields.Where(f => FieldValues.IsVisible(f, item.Payload)
            && (f.Type == FieldType.Reference ? Guid.TryParse(item.Payload.Get(f.Key), out var id) && id == target : item.Payload.LocationId(f.Key) == target))];
    }

    /// <summary>
    /// Alle Felder aller Arten, in denen ein Eintrag der Art <paramref name="typeKey"/> stehen kann; ohne Feld steht für den
    /// Ablageort des Originals, wo er Pflicht ist.
    /// </summary>
    public static IReadOnlyList<(ObjectTypeDefinition Type, FieldDefinition? Field)> To(string typeKey) =>
        [.. ObjectCatalog.Types.Where(t => !t.Singleton && ObjectCatalog.IsUsableArea(t.Area)).SelectMany(t =>
            t.Fields.Where(f => Accepts(f, typeKey)).Select(f => (t, (FieldDefinition?)f))
                .Concat(typeKey == ObjectCatalog.LocationType && t.OriginalLocationRequired ? [(t, null)] : []))];

    private static bool Accepts(FieldDefinition field, string typeKey) =>
        field.Type == FieldType.Reference ? field.ReferenceTypes.Contains(typeKey) : field.LinkTypes.Contains(typeKey);

    /// <summary>
    /// Trägt <paramref name="target"/> in das Feld <paramref name="key"/> eines neuen Eintrags ein und setzt die Auswahl, an der es
    /// hängt (das Fahrzeug an der KFZ-Versicherung). False, wenn das Feld diese Art nicht annimmt.
    /// </summary>
    public static bool Set(VaultPayload payload, ObjectTypeDefinition type, string? key, VaultItem target)
    {
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(target);
        if (key == VaultPayload.OriginalLocationKey && target.Type.Key == ObjectCatalog.LocationType)
        {
            payload.SetLocation(key, target.Id, target.Title);
            return true;
        }

        if (type.Field(key ?? string.Empty) is not { } field || !Accepts(field, target.Type.Key))
        {
            return false;
        }

        if (field.VisibleWhen is { } condition)
        {
            payload.Set(condition.FieldKey, condition.Values[0]);
        }

        if (field.Type == FieldType.Reference)
        {
            payload.Set(field.Key, target.Id.ToString());
        }
        else
        {
            payload.SetLocation(field.Key, target.Id, target.Title);
        }

        return true;
    }
}
