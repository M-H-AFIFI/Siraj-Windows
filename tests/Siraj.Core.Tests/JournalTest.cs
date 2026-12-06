using Siraj.Core.Devotions;
using Siraj.Core.Quran;
using Xunit;

namespace Siraj.Core.Tests;

public class JournalTest
{
    [Fact]
    public void JournalStorePersistsKhatmaStateAndIgnoresLegacyFields()
    {
        var dir = Path.Combine(Path.GetTempPath(), "siraj-journal-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "journal.json"), """
            {
              "adhkar": { "Morning": { "day": "2026-10-30", "counts": { "5": 3 } } },
              "tasbih": { "count": 33, "total": 99 },
              "fasts": { "2026-10-29": "voluntary" },
              "zakat": { "cash": 5000 },
              "khatma": {
                "startDate": "2026-11-01",
                "targetDays": 30,
                "startPage": 1,
                "completedDays": [1, 2, 3]
              }
            }
            """);

            int changedCount = 0;
            using (var store = new JournalStore(dir))
            {
                store.Changed += () => changedCount++;
                Assert.NotNull(store.Current.Khatma);
                Assert.Equal(30, store.Current.Khatma!.TargetDays);
                Assert.Equal([1, 2, 3], store.Current.Khatma.CompletedDays);

                store.Update(j => j.Khatma!.CompletedDays.Add(4));
                Assert.Equal(1, changedCount);
            }

            using (var reloaded = new JournalStore(dir))
            {
                Assert.NotNull(reloaded.Current.Khatma);
                Assert.Equal([1, 2, 3, 4], reloaded.Current.Khatma!.CompletedDays);
            }

            var written = File.ReadAllText(Path.Combine(dir, "journal.json"));
            Assert.DoesNotContain("adhkar", written);
            Assert.DoesNotContain("tasbih", written);

            File.WriteAllText(Path.Combine(dir, "journal.json"), "{ invalid json");
            using var broken = new JournalStore(dir);
            Assert.Null(broken.Current.Khatma);
            Assert.True(File.Exists(Path.Combine(dir, "journal.bad.json")));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void JournalStoreCreatesNewKhatmaCleanly()
    {
        var dir = Path.Combine(Path.GetTempPath(), "siraj-journal-new-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new DateOnly(2026, 12, 1);
            using (var store = new JournalStore(dir))
            {
                Assert.Null(store.Current.Khatma);
                store.Update(j => j.Khatma = KhatmaPlanner.Create(start, targetDays: 20, startPage: 1));
                store.Flush();
            }

            using var again = new JournalStore(dir);
            Assert.NotNull(again.Current.Khatma);
            Assert.Equal(20, again.Current.Khatma!.TargetDays);
            Assert.Equal("2026-12-01", again.Current.Khatma.StartDate);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
