using System.Text.Json;
using CsNews.Configuration;
using CsNews.News;
using Microsoft.Extensions.Logging.Abstractions;
using MySqlConnector;
using TUnit.Core;

namespace CsNews.Tests;

/// <summary>
/// The real <see cref="MySqlNewsStore"/> against a real MySQL engine, so every statement is parsed and bound the
/// way production does it (a fake never parses SQL). Runs only when <c>CSNEWS_TEST_MYSQL</c> holds a JDBC URL or
/// connection string of a THROWAWAY database loaded from <c>envfish-db/mysql/script01_createTable.sql</c>,
/// <c>script01_createView.sql</c> and <c>script02_Proc.sql</c> — it writes rows. Otherwise each test is a no-op:
/// <code>
/// docker run -d --name csnews-mysql -e MYSQL_ROOT_PASSWORD=probe -e MYSQL_DATABASE=envfish -p 13306:3306 mysql:8.0
/// CSNEWS_TEST_MYSQL="Server=127.0.0.1;Port=13306;Database=envfish;User ID=root;Password=probe"
/// </code>
/// </summary>
[NotInParallel]
public class MySqlEngineTests
{
    private static readonly string? Url = Environment.GetEnvironmentVariable("CSNEWS_TEST_MYSQL");

    private static MySqlNewsStore Store() =>
        new(MySqlUrl.Build(Url!, null, null), new NewsDbGuard(NullLogger<NewsDbGuard>.Instance));

    private static NewsWrite Article(string title, byte[]? photo, string lake, string fish) => new(
        title, "Ann Author", "https://a.example", "Daily Bugle", "https://s.example", null,
        "First paragraph mentions 50% of muskie_hunters.", "Second paragraph.", null, "CA", "2026-11-20T08:30:00",
        lake, fish, null, null,
        new NewsPhotoWrite(photo is null ? null : Convert.ToBase64String(photo), "Photo Credit", "a pike"),
        null, null);

    [Test]
    public async Task ReadsAndWrites_RoundTrip()
    {
        if (Url is null)
        {
            return;
        }
        MySqlNewsStore store = Store();
        CancellationToken ct = CancellationToken.None;
        string lake = Guid.NewGuid().ToString();
        string fish = Guid.NewGuid().ToString();
        byte[] photo = Enumerable.Range(0, 300).Select(i => (byte)i).ToArray();

        await store.PingAsync(ct);

        string id = await store.InsertAsync(Article("Engine test pike " + lake[..8], photo, lake, fish), ct);
        await Assert.That(id).IsNotEmpty();

        JsonElement? doc = await store.GetDocumentAsync(id, ct);
        await Assert.That(doc).IsNotNull();
        JsonElement? export = await store.ExportAsync(id, ct);
        await Assert.That(export).IsNotNull();
        await Assert.That(await store.GetDocumentAsync(Guid.NewGuid().ToString(), ct)).IsNull();

        byte[]? stored = await store.PhotoAsync(id, ct);
        await Assert.That(stored).IsEquivalentTo(photo);

        NewsListPage list = await store.ListAsync(null, 0, 20, NewsListOrder.Date, ct);
        await Assert.That(list.Items.Select(i => i.NewsId)).Contains(id);
        NewsListPage edited = await store.ListAsync("CA", 0, 20, NewsListOrder.Edited, ct);
        await Assert.That(edited.Total).IsGreaterThan(0);

        // Literal % and _ are escaped: "50% of muskie_" matches, "50x of" does not.
        NewsSearchPage hit = await store.SearchAsync(new NewsSearchQuery("50% of muskie_", [], "CA", 0, 10), ct);
        await Assert.That(hit.Items.Select(i => i.NewsId)).Contains(id);
        NewsSearchPage miss = await store.SearchAsync(new NewsSearchQuery("50x of", [], null, 0, 10), ct);
        await Assert.That(miss.Items.Select(i => i.NewsId)).DoesNotContain(id);
        NewsSearchPage byFish = await store.SearchAsync(new NewsSearchQuery("zzz-no-text-match", [fish, "other"], null, 0, 10), ct);
        await Assert.That(byFish.Items.Select(i => i.NewsId)).Contains(id);
        await Assert.That(byFish.Items.First(i => i.NewsId == id).FishIds).IsEquivalentTo(new[] { fish });

        await Assert.That((await store.LakeAsync(lake, 10, ct)).Items.Select(i => i.NewsId)).Contains(id);
        await Assert.That((await store.FishAsync(fish, 10, ct)).Items.Select(i => i.NewsId)).Contains(id);
        await Assert.That((await store.TaggedAsync(2000, ct)).Select(i => i.NewsId)).Contains(id);

        NewsDefaultPage home = await store.DefaultAsync(ct);
        await Assert.That(home.Items.Count).IsGreaterThan(0);

        await Assert.That(await store.UpdateAsync(id, Article("Engine test pike, edited", null, lake, fish), ct)).IsTrue();
        await Assert.That(await store.UpdateAsync(Guid.NewGuid().ToString(), Article("x", null, lake, fish), ct)).IsFalse();
        await Assert.That(await store.PhotoAsync(id, ct)).IsEquivalentTo(photo); // null slot-0 bytes keep the photo
    }

    /// <summary>One row with a chosen age, written directly: no procedure can back-date <c>stamp</c>.</summary>
    private static async Task<string> RowAsync(string age, bool published = true, string? lake = null,
        string? fish1 = null, string? fish2 = null, string? fish3 = null)
    {
        string id = Guid.NewGuid().ToString();
        await using var connection = new MySqlConnection(MySqlUrl.Build(Url!, null, null));
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "INSERT INTO news (news_id, news_title, news_source, news_publish, country, news_stamp, stamp, lake_id, fish1_id, fish2_id, fish3_id) "
            + $"VALUES (@id, 'recent', 'Bugle', @pub, 'CA', '2001-01-01', NOW(6) - INTERVAL {age}, @lake, @f1, @f2, @f3)", connection);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@pub", published);
        command.Parameters.AddWithValue("@lake", lake);
        command.Parameters.AddWithValue("@f1", fish1);
        command.Parameters.AddWithValue("@f2", fish2);
        command.Parameters.AddWithValue("@f3", fish3);
        await command.ExecuteNonQueryAsync();
        return id;
    }

    [Test]
    public async Task Recent_WindowPublishedAndTagged()
    {
        if (Url is null)
        {
            return;
        }
        MySqlNewsStore store = Store();
        CancellationToken ct = CancellationToken.None;
        string lake = Guid.NewGuid().ToString();
        string fishA = Guid.NewGuid().ToString();
        string fishB = Guid.NewGuid().ToString();

        // The article's own date is 2001 in every row, so only the created time can put one in the window.
        string inside = await RowAsync("71 HOUR", lake: lake);
        string outside = await RowAsync("73 HOUR", lake: lake);
        string draft = await RowAsync("1 HOUR", published: false, lake: lake);
        string untagged = await RowAsync("1 HOUR");
        string blankTags = await RowAsync("1 HOUR", lake: "", fish1: "", fish2: "", fish3: "");
        string thirdSlotOnly = await RowAsync("1 HOUR", fish3: fishB);
        string several = await RowAsync("1 HOUR", lake: lake, fish1: fishA, fish2: fishB, fish3: fishA);

        Dictionary<string, RecentNews> three = (await store.RecentAsync(3, 500, null, ct)).Items.ToDictionary(i => i.NewsId);
        await Assert.That(three.ContainsKey(inside)).IsTrue();
        await Assert.That(three.ContainsKey(outside)).IsFalse();
        await Assert.That(three.ContainsKey(draft)).IsFalse();
        await Assert.That(three.ContainsKey(untagged)).IsFalse();
        await Assert.That(three.ContainsKey(blankTags)).IsFalse();
        await Assert.That(three[thirdSlotOnly].LakeId).IsNull();
        await Assert.That(string.Join(",", three[thirdSlotOnly].FishIds)).IsEqualTo(fishB);
        await Assert.That(three[several].LakeId).IsEqualTo(lake);
        await Assert.That(string.Join(",", three[several].FishIds)).IsEqualTo(fishA + "," + fishB);
        await Assert.That(three[several].Source).IsEqualTo("Bugle");
        await Assert.That(three[several].Country).IsEqualTo("CA");
        await Assert.That((await store.RecentAsync(4, 500, null, ct)).Items.Select(i => i.NewsId)).Contains(outside);

        // UTC whatever zone the server writes `stamp` in: run this against a server whose time_zone is not UTC.
        DateTimeOffset created = DateTimeOffset.ParseExact(three[several].Created, "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal);
        await Assert.That((DateTimeOffset.UtcNow.AddHours(-1) - created).Duration()).IsLessThan(TimeSpan.FromMinutes(2));

        RecentNewsPage none = await store.RecentAsync(3, 500, 1, ct); // ids start at 1: nothing is before it
        await Assert.That(none.Items.Count).IsEqualTo(0);
        await Assert.That(none.NextBefore).IsNull();
    }

    [Test]
    public async Task Recent_CapIsReported_AndPagesReachEveryStoryOnce()
    {
        if (Url is null)
        {
            return;
        }
        MySqlNewsStore store = Store();
        CancellationToken ct = CancellationToken.None;
        string lake = Guid.NewGuid().ToString();
        var mine = new List<string>();
        for (int i = 0; i < 5; i++)
        {
            mine.Add(await RowAsync("5 MINUTE", lake: lake)); // equal ages: the order may not depend on the time
        }

        RecentNewsPage first = await store.RecentAsync(3, 2, null, ct);
        await Assert.That(first.Items.Count).IsEqualTo(2);
        await Assert.That(first.NextBefore).IsNotNull();
        // Newest first, so a caller that ignores nextBefore still gets the newest stories.
        await Assert.That(string.Join(",", first.Items.Select(i => i.NewsId))).IsEqualTo(mine[4] + "," + mine[3]);

        // A story that arrives between two pages must not shift the next one.
        string late = await RowAsync("0 MINUTE", lake: lake);
        var seen = first.Items.Select(i => i.NewsId).ToList();
        for (long? before = first.NextBefore; before is not null;)
        {
            RecentNewsPage page = await store.RecentAsync(3, 2, before, ct);
            seen.AddRange(page.Items.Select(i => i.NewsId));
            before = page.NextBefore;
        }
        await Assert.That(seen.Distinct().Count()).IsEqualTo(seen.Count);
        await Assert.That(string.Join(",", seen.Where(mine.Contains))).IsEqualTo(string.Join(",", Enumerable.Reverse(mine)));
        await Assert.That(seen).DoesNotContain(late);

        // Exactly full is not "more": a page that holds the whole window says so.
        int all = (await store.RecentAsync(3, 500, null, ct)).Items.Count;
        await Assert.That((await store.RecentAsync(3, all, null, ct)).NextBefore).IsNull();
        await Assert.That((await store.RecentAsync(3, all - 1, null, ct)).NextBefore).IsNotNull();
    }

    [Test]
    public async Task Recent_ADraftPublishedLater_AppearsWithItsFirstCreatedTime()
    {
        if (Url is null)
        {
            return;
        }
        MySqlNewsStore store = Store();
        CancellationToken ct = CancellationToken.None;
        string draft = await RowAsync("20 HOUR", published: false);
        string newer = await RowAsync("1 HOUR", lake: Guid.NewGuid().ToString());
        string fish = Guid.NewGuid().ToString();

        await Assert.That((await store.RecentAsync(3, 500, null, ct)).Items.Select(i => i.NewsId)).DoesNotContain(draft);
        await store.PublishAsync(new NewsPublishRequest(draft, "Late", "A", "S", null, null, "2026-11-21T10:00:00", null,
            "p0", null, null, "US", null, fish, null, null), ct);

        // It appears BEHIND a newer story: why a sweep re-reads the window instead of keeping a cursor.
        List<string> ids = (await store.RecentAsync(3, 500, null, ct)).Items.Select(i => i.NewsId).ToList();
        await Assert.That(ids).Contains(draft);
        await Assert.That(ids.IndexOf(draft)).IsGreaterThan(ids.IndexOf(newer));
    }

    [Test]
    public async Task AdminDraftPublishPhoto()
    {
        if (Url is null)
        {
            return;
        }
        MySqlNewsStore store = Store();
        CancellationToken ct = CancellationToken.None;

        string draft = await store.CreateDraftAsync(ct);
        await Assert.That(draft.Length).IsEqualTo(36);
        await Assert.That(await store.PhotoAsync(draft, ct)).IsNull(); // a draft's photo is never served

        NewsPublishResult published = await store.PublishAsync(new NewsPublishRequest(draft, "Published draft", "A", "S",
            null, null, "2026-11-21T10:00:00", null, "p0", null, null, "US", null, null, null, null), ct);
        await Assert.That(published).IsEqualTo(new NewsPublishResult(draft, "updated"));

        NewsPhotoUpdateResult photo = await store.UpdatePhotoAsync(draft, 0, new byte[200], "credit", null, ct);
        await Assert.That(photo).IsEqualTo(new NewsPhotoUpdateResult(true, true));
        NewsPhotoUpdateResult unknown = await store.UpdatePhotoAsync(Guid.NewGuid().ToString(), 1, new byte[10], null, null, ct);
        await Assert.That(unknown.Found).IsFalse();
        await Assert.That((await store.PhotoAsync(draft, ct))!.Length).IsEqualTo(200);
    }
}
