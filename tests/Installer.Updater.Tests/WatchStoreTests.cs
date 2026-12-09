using Installer.Updater.Watch;

namespace Installer.Updater.Tests;

public class WatchStoreTests
{
    [Fact]
    public void WatchStore_round_trips_and_survives_a_crash_mid_write()
    {
        var path = Path.Combine(Fixtures.NewDir(), "theo-doi.json");
        var store = new WatchStore(path);
        Assert.Empty(store.Load());

        var items = new List<WatchItem>
        {
            new("winget:Google.Chrome", "winget:Google.Chrome", "Google Chrome", "CN=Google LLC, O=Google LLC", false, "143.0", new string('a', 64),
                @"D:\tai về\chrome.msi", "142.0", null, null, 123L),
            new("zalo", "url:https://zalo.me/x.zip#bin/ZaloSetup.exe", "Zalo", null, true, null, null, null, null, "\"e\"", "Mon, 08 Dec 2026 01:00:00 GMT", null),
        };
        store.Save(items);
        File.WriteAllText(path + ".tmp", "[{\"Key\":\"cut mid wri");   // a crash while writing the next save
        Assert.Equal(items, new WatchStore(path).Load());

        store.Save(items.Take(1));
        Assert.Equal(items.Take(1), store.Load());
        Assert.False(File.Exists(path + ".tmp"));

        File.WriteAllText(path, "[null," + File.ReadAllText(path).TrimStart()[1..]);   // a hand-edited list
        Assert.Equal(items.Take(1), store.Load());
    }
}
