using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using EnvMap.Maps;
using EnvMap.Web.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;
using TUnit.Core;
using static EnvMap.Tests.EnvMapApiTests;

namespace EnvMap.Tests;

/// <summary>The document API (<c>/lake/{lakeId}/documents</c>) over a fake store: routes, file rules, status codes.</summary>
public class LakeDocumentApiTests
{
    private const string Lake = "a55caadf-2892-e811-9104-00155d007b12";
    private const string Url = "/api/v1/envmap/lake/" + Lake + "/documents";

    private static readonly byte[] Pdf = "%PDF-1.7\n%fake"u8.ToArray();
    private static readonly byte[] Docx = [0x50, 0x4B, 0x03, 0x04, 0x14, 0x00];
    private static readonly byte[] Doc = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00];

    [Test]
    public async Task List_AddsTypeNameAndContentType()
    {
        var store = new FakeStore();
        store.Documents.Add(new LakeDocumentRow(3, "survey.pdf", "Survey", "MNR", null, 14, "2026-12-01T10:00:00Z"));
        store.Documents.Add(new LakeDocumentRow(4, "notes.txt", null, null, null, 5, null));
        await using WebApplicationFactory<Program> factory = Factory(store);

        JsonElement body = await factory.CreateClient()
            .GetFromJsonAsync<JsonElement>($"/api/v1/envmap/lake/{Lake.ToUpperInvariant()}/documents");

        JsonElement first = body.GetProperty("data")[0];
        await Assert.That(first.GetProperty("typeName").GetString()).IsEqualTo("PDF");
        await Assert.That(first.GetProperty("contentType").GetString()).IsEqualTo("application/pdf");
        await Assert.That(first.GetProperty("size").GetInt64()).IsEqualTo(14);
        await Assert.That(body.GetProperty("data")[1].GetProperty("typeName").GetString()).IsEqualTo("Text");
    }

    [Test]
    public async Task File_PdfIsInline_DocxIsADownload_UnknownIs404()
    {
        var store = new FakeStore { DocumentFile = Pdf };
        store.Documents.Add(new LakeDocumentRow(1, "survey.pdf", null, null, null, Pdf.Length, null));
        store.Documents.Add(new LakeDocumentRow(2, "report.docx", null, null, null, Pdf.Length, null));
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage pdf = await client.GetAsync($"{Url}/1/file");
        HttpResponseMessage docx = await client.GetAsync($"{Url}/2/file");
        HttpResponseMessage unknown = await client.GetAsync($"{Url}/99/file");

        await Assert.That(pdf.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(pdf.Content.Headers.ContentType!.MediaType).IsEqualTo("application/pdf");
        await Assert.That(pdf.Content.Headers.ContentDisposition).IsNull();
        await Assert.That((await pdf.Content.ReadAsByteArrayAsync()).SequenceEqual(Pdf)).IsTrue();
        await Assert.That(pdf.Headers.GetValues("X-Content-Type-Options").Single()).IsEqualTo("nosniff");
        await Assert.That(docx.Content.Headers.ContentDisposition!.FileName!.Trim('"')).IsEqualTo("report.docx");
        await Assert.That(unknown.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task File_LargeDocument_IsSentInParts()
    {
        byte[] file = new byte[EnvMapController.FilePartBytes + 5];
        Array.Fill(file, (byte)'a');
        var store = new FakeStore { DocumentFile = file };
        store.Documents.Add(new LakeDocumentRow(5, "big.txt", null, null, null, file.Length, null));
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync($"{Url}/5/file");
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        await Assert.That(response.Content.Headers.ContentType!.MediaType).IsEqualTo("text/plain");
        await Assert.That(body.Length).IsEqualTo(file.Length);
        await Assert.That(store.PartReads.Count).IsEqualTo(2);
    }

    [Test]
    [Arguments("C:\\docs\\Survey.PDF", "pdf")]
    [Arguments("report.docx", "docx")]
    [Arguments("old.doc", "doc")]
    [Arguments("notes.txt", "txt")]
    [Arguments("data.csv", "csv")]
    [Arguments("text.rtf", "rtf")]
    public async Task Create_AcceptsTheDocumentFormats_201(string name, string format)
    {
        byte[] file = format switch
        {
            "pdf" => Pdf,
            "docx" => Docx,
            "doc" => Doc,
            "rtf" => @"{\rtf1 hello}"u8.ToArray(),
            _ => Encoding.UTF8.GetBytes("Lac Supérieur, 82000 km²\n"),
        };
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync(Url,
            new { name, data = Convert.ToBase64String(file), title = " Survey ", author = "  " });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.Created);
        LakeDocumentRecord written = store.LastDocumentInsert!;
        await Assert.That(written.Name).IsEqualTo(name.Contains('\\') ? "Survey.PDF" : name);
        await Assert.That(written.Title).IsEqualTo("Survey");
        await Assert.That(written.Author).IsNull();
        await Assert.That(written.File.SequenceEqual(file)).IsTrue();
    }

    [Test]
    public async Task Create_ExistingDocument_Is200WithItsId()
    {
        var store = new FakeStore { DocumentInsertStatus = "existing" };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync(Url,
            new { name = "a.pdf", data = Convert.ToBase64String(Pdf) });
        JsonElement body = await response.Content.ReadFromJsonAsync<JsonElement>();

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(body.GetProperty("data").GetProperty("id").GetInt32()).IsEqualTo(21);
        await Assert.That(body.GetProperty("data").GetProperty("status").GetString()).IsEqualTo("existing");
    }

    [Test]
    [Arguments("""{"name":"page.html","data":"PGh0bWw+"}""")]
    [Arguments("""{"name":"virus.exe","data":"TVo="}""")]
    [Arguments("""{"name":"fake.pdf","data":"TVo="}""")]
    [Arguments("""{"name":"fake.docx","data":"JVBERi0="}""")]
    [Arguments("""{"name":"binary.txt","data":"AAEC"}""")]
    [Arguments("""{"name":"latin1.txt","data":"6Q=="}""")]
    [Arguments("""{"name":"a.pdf","data":"not base64!"}""")]
    [Arguments("""{"name":"a.pdf"}""")]
    [Arguments("""{"data":"JVBERi0="}""")]
    [Arguments("""{"name":"dir/","data":"JVBERi0="}""")]
    public async Task Create_BadBody_Is400_AndNeverReachesTheStore(string json)
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().PostAsync(Url,
            new StringContent(json, Encoding.UTF8, "application/json"));

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
        await Assert.That(store.Calls).IsEqualTo(0);
    }

    [Test]
    public async Task Create_TooLargeFile_Is400()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store, b => b.UseSetting("EnvMap:MaxFileBytes", "4"));

        HttpResponseMessage response = await factory.CreateClient().PostAsJsonAsync(Url,
            new { name = "a.txt", data = Convert.ToBase64String("hello"u8.ToArray()) });

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Delete_FoundIs200_UnknownIs404_BadLakeIs400()
    {
        var store = new FakeStore();
        await using WebApplicationFactory<Program> factory = Factory(store);
        HttpClient client = factory.CreateClient();

        HttpResponseMessage ok = await client.DeleteAsync($"{Url}/7");
        store.DocumentDeleteFound = false;
        HttpResponseMessage missing = await client.DeleteAsync($"{Url}/7");
        HttpResponseMessage badLake = await client.DeleteAsync("/api/v1/envmap/lake/not-a-guid/documents/7");

        await Assert.That(ok.StatusCode).IsEqualTo(HttpStatusCode.OK);
        await Assert.That(store.LastDocumentDelete).IsEqualTo((Lake, 7));
        await Assert.That(missing.StatusCode).IsEqualTo(HttpStatusCode.NotFound);
        await Assert.That(badLake.StatusCode).IsEqualTo(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task DatabaseDown_Is503()
    {
        var store = new FakeStore { Down = true };
        await using WebApplicationFactory<Program> factory = Factory(store);

        HttpResponseMessage response = await factory.CreateClient().GetAsync(Url);

        await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.ServiceUnavailable);
    }
}
