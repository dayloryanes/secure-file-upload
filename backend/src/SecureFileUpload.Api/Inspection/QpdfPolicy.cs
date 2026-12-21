using System.Text.Json;

namespace SecureFileUpload.Api.Inspection;

internal static class QpdfPolicy
{
    private static readonly HashSet<string> ProhibitedKeys =
    [
        "/AA", "/OpenAction", "/JS", "/JavaScript", "/EmbeddedFiles", "/EF", "/AF", "/XFA",
        "/RichMediaContent", "/RichMediaSettings", "/Collection"
    ];

    private static readonly HashSet<string> ProhibitedActions =
    [
        "/JavaScript", "/Launch", "/GoToR", "/GoToE", "/SubmitForm", "/ImportData", "/Rendition",
        "/Movie", "/Sound", "/RichMediaExecute", "/SetOCGState", "/Named", "/ResetForm", "/Hide",
        "/Trans", "/Thread", "/GoTo3DView"
    ];

    private static readonly HashSet<string> ProhibitedTypes =
    [
        "/Filespec", "/EmbeddedFile", "/FileAttachment", "/RichMedia", "/Screen", "/3D", "/Movie", "/Sound"
    ];

    public static InspectionResult Evaluate(JsonElement root)
    {
        if (!TryProperty(root, "version", out var version) || version.ValueKind != JsonValueKind.Number ||
            !version.TryGetInt32(out var schemaVersion) || schemaVersion != 2 ||
            !TryProperty(root, "encrypt", out var encryption) || !TryProperty(encryption, "encrypted", out var encrypted) ||
            encrypted.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            !TryProperty(root, "attachments", out var attachments) || attachments.ValueKind != JsonValueKind.Object ||
            !TryProperty(root, "qpdf", out var qpdf) || qpdf.ValueKind != JsonValueKind.Array || qpdf.GetArrayLength() != 2 ||
            qpdf[1].ValueKind != JsonValueKind.Object)
        {
            return InspectionResult.Unavailable("qpdf returned incomplete policy data.");
        }

        if (encrypted.GetBoolean())
        {
            return InspectionResult.Rejected("Encrypted PDFs are prohibited.");
        }

        if (attachments.EnumerateObject().Any())
        {
            return InspectionResult.Rejected("PDF attachments are prohibited.");
        }

        var objects = qpdf[1];
        if (!TryProperty(objects, "trailer", out var trailerObject) || !TryProperty(trailerObject, "value", out var trailer) ||
            !TryProperty(trailer, "/Root", out var rootReference) || !TryResolve(rootReference, objects, out var catalog) ||
            ReadName(catalog, "/Type") != "/Catalog" || !TryProperty(catalog, "/Pages", out var pageTree) ||
            !TryResolve(pageTree, objects, out var pages) || ReadName(pages, "/Type") != "/Pages")
        {
            return InspectionResult.Rejected("The PDF catalog or page tree is invalid.");
        }

        return ContainsProhibitedContent(objects, objects)
            ? InspectionResult.Rejected("PDF contains a prohibited action or attachment.")
            : InspectionResult.Passed();
    }

    private static bool ContainsProhibitedContent(JsonElement element, JsonElement objects)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            return element.EnumerateArray().Any(value => ContainsProhibitedContent(value, objects));
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var action = ReadName(element, "/S");
        if ((action is not null && ProhibitedActions.Contains(action)) ||
            (action == "/URI" && !IsOrdinaryWebLink(element, objects)) ||
            (ReadName(element, "/Type") is { } type && ProhibitedTypes.Contains(type)) ||
            (ReadName(element, "/Subtype") is { } subtype && ProhibitedTypes.Contains(subtype)) ||
            (TryProperty(element, "stream", out var stream) && TryProperty(stream, "dict", out var dictionary) &&
                TryProperty(dictionary, "/F", out _)))
        {
            return true;
        }

        foreach (var property in element.EnumerateObject())
        {
            if (ProhibitedKeys.Contains(property.Name) ||
                (property.Name == "/A" && IsActionContainer(element) && !IsAllowedAction(property.Value, objects)) ||
                ContainsProhibitedContent(property.Value, objects))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsActionContainer(JsonElement element) =>
        ReadName(element, "/Type") == "/Annot" || TryProperty(element, "/Rect", out _) ||
        TryProperty(element, "/Title", out _) || TryProperty(element, "/FT", out _);

    private static bool IsAllowedAction(JsonElement action, JsonElement objects)
    {
        if (!TryResolve(action, objects, out var resolved) || TryProperty(resolved, "/Next", out _))
        {
            return false;
        }

        return ReadName(resolved, "/S") switch
        {
            "/URI" => IsOrdinaryWebLink(resolved, objects),
            "/GoTo" => true,
            _ => false,
        };
    }

    private static bool IsOrdinaryWebLink(JsonElement action, JsonElement objects)
    {
        if (TryProperty(action, "/Next", out _) || !TryProperty(action, "/URI", out var uri) ||
            !TryResolve(uri, objects, out var resolved) || resolved.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var value = resolved.GetString()!;
        return value.StartsWith("u:", StringComparison.Ordinal) &&
            Uri.TryCreate(value[2..], UriKind.Absolute, out var link) &&
            link.Scheme is "http" or "https" && !string.IsNullOrEmpty(link.Host);
    }

    private static string? ReadName(JsonElement element, string name) =>
        TryProperty(element, name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool TryResolve(JsonElement element, JsonElement objects, out JsonElement resolved)
    {
        resolved = element;
        if (element.ValueKind != JsonValueKind.String || !element.GetString()!.EndsWith(" R", StringComparison.Ordinal))
        {
            return true;
        }

        return TryProperty(objects, "obj:" + element.GetString(), out var indirect) &&
            TryProperty(indirect, "value", out resolved);
    }

    private static bool TryProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out value);
    }
}
