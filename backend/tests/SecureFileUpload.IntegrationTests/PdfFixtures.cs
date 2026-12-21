using System.Globalization;
using System.Text;

namespace SecureFileUpload.IntegrationTests;

internal static class PdfFixtures
{
    public static byte[] Create(string catalog = "", string page = "", params string[] additionalObjects)
    {
        string[] objects =
        [
            $"<< /Type /Catalog /Pages 2 0 R {catalog} >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << >> /Contents 4 0 R {page} >>",
            "<< /Length 0 >>\nstream\nendstream",
            .. additionalObjects,
        ];

        var data = new StringBuilder("%PDF-1.7\n");
        var offsets = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            offsets.Add(data.Length);
            data.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = data.Length;
        data.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            data.Append(CultureInfo.InvariantCulture, $"{offset:0000000000} 00000 n \n");
        }

        data.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(data.ToString());
    }
}
