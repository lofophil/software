using System.IO;
using Microsoft.Data.Sqlite;
using OmniDeck.App.Shell;
using OmniDeck.Core.Accounts;
using OmniDeck.Core.Data;

[assembly: DoNotParallelize]

namespace OmniDeck.Tests.Columns;

[TestClass]
public static class Assembly
{
    /// <summary>No test may ever find the real WeChat of this computer.</summary>
    [AssemblyInitialize]
    public static void Start(TestContext _) => WeChat.StandIn.Offer();

    [AssemblyCleanup]
    public static void Cleanup() => TestApp.DeleteFolders();
}

[TestClass]
public sealed class DataTests
{
    private readonly string _folder = TestApp.NewFolder();
    private string DbFile => Path.Combine(_folder, "omnideck.db");

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_folder, recursive: true);

    [TestMethod]
    public void FirstRun_CreatesFivePlatformsOnce()
    {
        using var db = Database.Open(DbFile);
        FirstRun.EnsureDefaults(db, "我的平台", "主号");
        FirstRun.EnsureDefaults(db, "我的平台", "主号");

        var store = new ColumnStore(db);
        var workspace = store.Workspaces().Single();
        Assert.AreEqual("我的平台", workspace.Name);
        CollectionAssert.AreEqual(Platform.OpenedAtFirst.Select(p => p.HomeUrl).ToArray(), store.Columns(workspace.Id).ConvertAll(c => c.HomeUrl));
        var accounts = new AccountStore(db).All();
        Assert.IsTrue(accounts.TrueForAll(a => a.Name == "主号"));
        Assert.AreEqual(5, accounts.Select(a => a.Profile).Distinct().Count());
    }

    [TestMethod]
    public void Columns_KeepOrderWidthZoomSoundAfterReopen()
    {
        long workspace, first, second, third;
        using (var db = Database.Open(DbFile))
        {
            var store = new ColumnStore(db);
            var account = new AccountStore(db).Create("a.test", "甲");
            workspace = store.AddWorkspace("一");
            first = store.Add(workspace, account.Id, "https://a.test/1").Id;
            second = store.Add(workspace, account.Id, "https://a.test/2").Id;
            third = store.Add(workspace, account.Id, "https://a.test/3", index: 1).Id;
            store.Update(store.Column(first)! with { Width = 512, Zoom = 0.9, Sound = SoundMode.On, KeepAlive = true });
            store.SaveView(workspace, second, third, 1);
        }
        using (var db = Database.Open(DbFile))
        {
            var store = new ColumnStore(db);
            CollectionAssert.AreEqual(new[] { first, third, second }, store.Columns(workspace).ConvertAll(c => c.Id));
            var column = store.Column(first)!;
            Assert.AreEqual((512d, 0.9, SoundMode.On, true), (column.Width, column.Zoom, column.Sound, column.KeepAlive));
            var saved = store.Workspace(workspace)!;
            Assert.AreEqual((second, third, 1), (saved.ActiveColumnId, saved.MaximizedColumnId, saved.ScrollIndex));
        }
    }

    [TestMethod]
    public void Transaction_RollsBackEverythingOnError()
    {
        using var db = Database.Open(DbFile);
        Assert.ThrowsExactly<InvalidOperationException>(() => db.InTransaction(() =>
        {
            db.SetSetting("a", "1");
            db.InTransaction(() => db.SetSetting("b", "2"));
            throw new InvalidOperationException();
        }));
        Assert.IsNull(db.GetSetting("a"));
        Assert.IsNull(db.GetSetting("b"));
        db.SetSetting("a", "3");
        Assert.AreEqual("3", db.GetSetting("a"));
    }

    [TestMethod]
    public void Favorites_IndexFollowsInsertUpdateDelete()
    {
        using var db = Database.Open(DbFile);
        long Count(string word) => db.Scalar<long>("SELECT COUNT(*) FROM favorites_fts WHERE favorites_fts MATCH $w", ("$w", $"\"{word}\""));
        var id = db.Insert("INSERT INTO favorites(url, title, site, created_at) VALUES('https://a.test/', '央行宣布降息', 'a.test', '2026-01-01')");
        Assert.AreEqual(1, Count("宣布降"));
        db.Execute("UPDATE favorites SET title='天气预报更新' WHERE id=$id", ("$id", id));
        Assert.AreEqual(0, Count("宣布降"));
        Assert.AreEqual(1, Count("天气预"));
        db.Execute("DELETE FROM favorites WHERE id=$id", ("$id", id));
        Assert.AreEqual(0, Count("天气预"));
    }

    [TestMethod]
    public void DamagedDatabase_RestoresBackupAndKeepsTheDamagedFile()
    {
        using (var db = Database.Open(DbFile))
        {
            db.SetSetting("k", "saved");
            db.BackUp();
        }
        File.WriteAllText(DbFile, new string('x', 5000));

        using var restored = Database.Open(DbFile);
        Assert.AreEqual(DatabaseOpenResult.RestoredFromBackup, restored.OpenResult);
        Assert.AreEqual("saved", restored.GetSetting("k"));
        Assert.HasCount(1, Directory.GetFiles(_folder, "omnideck.db.damaged-*"));
    }

    [TestMethod]
    public void DamagedDatabaseAndBackup_StartsEmpty()
    {
        File.WriteAllText(DbFile, new string('x', 5000));
        File.WriteAllText(Database.BackupOf(DbFile), new string('y', 5000));
        using var db = Database.Open(DbFile);
        Assert.AreEqual(DatabaseOpenResult.CreatedAfterDamage, db.OpenResult);
        Assert.HasCount(2, Directory.GetFiles(_folder, "omnideck.db.damaged-*"));
    }

    // ---- Restoring without losing anything ----

    /// <summary>Three favourites in the database and in a backup that is due to be replaced.</summary>
    private void SeedFavorites()
    {
        using (var db = Database.Open(DbFile))
        {
            for (var i = 0; i < 3; i++)
                db.Insert("INSERT INTO favorites(url, title, site, created_at) VALUES($u, 't', 'a.test', '2026-01-01')", ("$u", $"https://a.test/{i}"));
            db.BackUp();
        }
        File.SetLastWriteTimeUtc(Database.BackupOf(DbFile), DateTime.UtcNow.AddDays(-2));
    }

    private static long Favorites(Database db) => db.Scalar<long>("SELECT COUNT(*) FROM favorites");

    private long FavoritesInBackup()
    {
        using var connection = new SqliteConnection($"Data Source={Database.BackupOf(DbFile)};Mode=ReadWrite;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM favorites";
        return (long)command.ExecuteScalar()!;
    }

    private string[] SetAside(string pattern = "*") => Directory.GetFiles(_folder, "omnideck.db.damaged-" + pattern);

    private void AssertRestored()
    {
        using (var db = Database.Open(DbFile))
        {
            Assert.AreEqual(DatabaseOpenResult.RestoredFromBackup, db.OpenResult);
            Assert.AreEqual(3, Favorites(db));
        }
        Assert.AreEqual(3, FavoritesInBackup());
        using var again = Database.Open(DbFile);
        Assert.AreEqual((DatabaseOpenResult.Normal, 3L), (again.OpenResult, Favorites(again)));
    }

    [TestMethod]
    public void MissingDatabase_RestoresTheBackupAndKeepsLeftovers()
    {
        SeedFavorites();
        File.Delete(DbFile);
        File.WriteAllText(DbFile + "-wal", "wal");
        File.WriteAllText(DbFile + "-shm", "shm");
        AssertRestored();
        Assert.AreEqual("wal", File.ReadAllText(SetAside("*-wal").Single()));
        Assert.AreEqual("shm", File.ReadAllText(SetAside("*-shm").Single()));
    }

    [TestMethod]
    public void EmptyFile_RestoresTheBackupAndKeepsLeftovers()
    {
        SeedFavorites();
        File.WriteAllBytes(DbFile, []);
        File.WriteAllText(DbFile + "-wal", "wal");
        AssertRestored();
        Assert.AreEqual("wal", File.ReadAllText(SetAside("*-wal").Single()));
        Assert.HasCount(2, SetAside());
    }

    [TestMethod]
    public void RestoreFails_ChangesNothingAndTheNextStartRestores()
    {
        SeedFavorites();
        File.WriteAllText(DbFile, new string('x', 5000));
        var backup = File.ReadAllBytes(Database.BackupOf(DbFile));
        using (File.Open(Database.BackupOf(DbFile), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => Database.Open(DbFile));

        Assert.AreEqual(new string('x', 5000), File.ReadAllText(DbFile));
        CollectionAssert.AreEqual(backup, File.ReadAllBytes(Database.BackupOf(DbFile)));
        Assert.IsEmpty(SetAside());
        AssertRestored();
        Assert.HasCount(1, SetAside());
    }

    [TestMethod]
    public void RestoreFails_WhenALeftoverCannotBeRenamed_ChangesNothing()
    {
        SeedFavorites();
        File.WriteAllBytes(DbFile, []);
        File.WriteAllText(DbFile + "-wal", "wal");
        using (File.Open(DbFile + "-wal", FileMode.Open, FileAccess.Read, FileShare.Read)) // the second of the two files to rename
            Assert.Throws<IOException>(() => Database.Open(DbFile));
        Assert.AreEqual(0, new FileInfo(DbFile).Length);
        Assert.IsEmpty(SetAside());
        Assert.AreEqual(3, FavoritesInBackup());
        AssertRestored();
    }

    [TestMethod]
    public void DatabaseWithoutTables_DoesNotReplaceTheBackup()
    {
        SeedFavorites();
        File.Delete(DbFile);
        using (var connection = new SqliteConnection($"Data Source={DbFile};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL"; // as far as an interrupted first start gets
            command.ExecuteNonQuery();
        }
        Assert.IsGreaterThan(0, new FileInfo(DbFile).Length);
        AssertRestored();
    }

    [TestMethod]
    public void UnusableBackup_IsKeptWhenANewDatabaseIsCreated()
    {
        File.WriteAllText(Database.BackupOf(DbFile), new string('y', 5000));
        File.SetLastWriteTimeUtc(Database.BackupOf(DbFile), DateTime.UtcNow.AddDays(-2));
        using var db = Database.Open(DbFile);
        Assert.AreEqual(DatabaseOpenResult.CreatedAfterDamage, db.OpenResult);
        Assert.AreEqual(new string('y', 5000), File.ReadAllText(SetAside("*-bak").Single()));
    }

    [TestMethod]
    public void EmptyBackup_CountsAsUnusable()
    {
        File.WriteAllText(DbFile, new string('x', 5000));
        File.WriteAllBytes(Database.BackupOf(DbFile), []);
        using var db = Database.Open(DbFile);
        Assert.AreEqual(DatabaseOpenResult.CreatedAfterDamage, db.OpenResult);
    }

    [TestMethod]
    public void ReadOnlyBackup_CanBeRestored()
    {
        SeedFavorites();
        File.Delete(DbFile);
        File.SetAttributes(Database.BackupOf(DbFile), FileAttributes.ReadOnly);
        try
        {
            using var db = Database.Open(DbFile);
            db.SetSetting("k", "v");
            Assert.AreEqual(3, Favorites(db));
        }
        finally
        {
            File.SetAttributes(Database.BackupOf(DbFile), FileAttributes.Normal);
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void DailyBackupFails_IsLoggedAndTheDatabaseOpens(bool readOnly)
    {
        SeedFavorites();
        var backup = Database.BackupOf(DbFile);
        var log = new AppLog(Path.Combine(_folder, "logs"));
        if (readOnly) File.SetAttributes(backup, FileAttributes.ReadOnly);
        try
        {
            using var inUse = readOnly ? null : File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var db = Database.Open(DbFile, log);
            Assert.AreEqual((DatabaseOpenResult.Normal, 3L), (db.OpenResult, Favorites(db)));
        }
        finally
        {
            File.SetAttributes(backup, FileAttributes.Normal);
        }
        StringAssert.Contains(File.ReadAllText(log.CurrentFile), "daily-backup-failed");
        Assert.AreEqual(3, FavoritesInBackup());
    }

    [TestMethod]
    public void BackupBeforeAnUpgradeFails_StopsBeforeTheUpgrade()
    {
        SeedFavorites();
        var backup = Database.BackupOf(DbFile);
        var migrations = Database.Migrations;
        File.SetAttributes(backup, FileAttributes.ReadOnly);
        try
        {
            Database.Migrations = [.. migrations, "CREATE TABLE added(id INTEGER)"];
            Assert.ThrowsExactly<UnauthorizedAccessException>(() => Database.Open(DbFile));
        }
        finally
        {
            Database.Migrations = migrations;
            File.SetAttributes(backup, FileAttributes.Normal);
        }
        using var db = Database.Open(DbFile); // would be refused as too new if the upgrade had happened
        Assert.AreEqual(3, Favorites(db));
    }

    /// <summary>Versions 1.0.0 to 2.1.0 have the first schema.</summary>
    [TestMethod]
    public void DatabaseOfAnEarlierVersion_KeepsEverythingAndIsBackedUpFirst()
    {
        var migrations = Database.Migrations;
        long workspace;
        try
        {
            Database.Migrations = [migrations[0]];
            using var old = Database.Open(DbFile);
            var account = new AccountStore(old).Create("a.test", "甲");
            workspace = old.Insert("INSERT INTO workspaces(name, sort, layout, main_ratio, scroll_index) VALUES('旧的', 0, 'grid', 0.6, 1)");
            for (var i = 0; i < 3; i++) new ColumnStore(old).Add(workspace, account.Id, $"https://a.test/{i}");
            old.Insert("INSERT INTO favorites(url, title, site, created_at) VALUES('https://a.test/', '央行宣布降息', 'a.test', '2026-01-01')");
            old.SetSetting("language", "en-US");
        }
        finally
        {
            Database.Migrations = migrations;
        }
        File.Delete(Database.BackupOf(DbFile));

        using (var db = Database.Open(DbFile))
        {
            var store = new ColumnStore(db);
            var saved = store.Workspace(workspace)!;
            Assert.AreEqual(("旧的", "grid", 0.6, 1), (saved.Name, saved.Layout, saved.MainRatio, saved.ScrollIndex));
            Assert.AreEqual((0.5, 0.5), (saved.RowRatio, saved.GridRatio), "looks as before");
            Assert.HasCount(3, store.Columns(workspace));
            Assert.AreEqual((1L, "en-US"), (Favorites(db), db.GetSetting("language")));
            store.SaveSplit(workspace, 0.7, 0.3);
            Assert.AreEqual((0.7, 0.3), (store.Workspace(workspace)!.RowRatio, store.Workspace(workspace)!.GridRatio));
        }
        Assert.AreEqual(1, FavoritesInBackup());
        using var backup = new SqliteConnection($"Data Source={Database.BackupOf(DbFile)};Mode=ReadWrite;Pooling=False");
        backup.Open();
        using var version = backup.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.AreEqual(1L, version.ExecuteScalar(), "the earlier version can still open the backup");
    }

    [TestMethod]
    public void NewerDatabase_IsRefusedAndUntouched()
    {
        using (var db = Database.Open(DbFile)) db.Execute("PRAGMA user_version=999");
        Assert.ThrowsExactly<DatabaseTooNewException>(() => Database.Open(DbFile));
        Assert.IsEmpty(Directory.GetFiles(_folder, "omnideck.db.damaged-*"));
    }

    [TestMethod]
    public void DataPaths_PortableMarkerDecides()
    {
        var local = Path.Combine(_folder, "local");
        Assert.AreEqual(Path.Combine(local, "OmniDeck"), DataPaths.Resolve(_folder, local).Root);
        File.WriteAllText(Path.Combine(_folder, DataPaths.PortableMarker), "");
        var portable = DataPaths.Resolve(_folder, local);
        Assert.IsTrue(portable.IsPortable);
        Assert.AreEqual(Path.Combine(_folder, "Data"), portable.Root);
        portable.EnsureWritable();
        Assert.IsEmpty(Directory.GetFiles(portable.Root));

        var chosen = DataPaths.Resolve(_folder, local, Path.Combine(_folder, "chosen"));
        Assert.AreEqual((Path.Combine(_folder, "chosen"), false, true), (chosen.Root, chosen.IsPortable, chosen.IsChosen));
        Assert.AreEqual(portable.Root, DataPaths.Resolve(_folder, local, " ").Root);
    }

    [TestMethod]
    public void DataPaths_UnusableFolderThrows()
    {
        var file = Path.Combine(_folder, "file");
        File.WriteAllText(file, "");
        Assert.Throws<IOException>(() => new DataPaths(Path.Combine(file, "sub")).EnsureWritable());
    }

    [TestMethod]
    public void Log_NeverContainsExceptionMessages()
    {
        var log = new AppLog(_folder);
        try
        {
            throw new InvalidOperationException("https://secret.example/token", new IOException("https://inner.example/"));
        }
        catch (InvalidOperationException e)
        {
            log.Write("test-event", 7, e);
        }
        var text = File.ReadAllText(log.CurrentFile);
        StringAssert.Contains(text, "test-event column=7 [System.InvalidOperationException 0x");
        StringAssert.Contains(text, nameof(Log_NeverContainsExceptionMessages));
        Assert.DoesNotContain("http", text);
        Assert.DoesNotContain("example", text);
    }

    [TestMethod]
    public void Log_KeepsThreeFiles()
    {
        var log = new AppLog(_folder, maxBytes: 200);
        for (var i = 0; i < 60; i++) log.Write("event");
        var files = Directory.GetFiles(_folder, "*.log");
        Assert.HasCount(3, files);
        Assert.IsTrue(files.All(f => new FileInfo(f).Length < 400));
    }

    [TestMethod]
    public async Task SingleInstance_SecondCopySignalsTheFirst()
    {
        using var first = SingleInstance.TryAcquire(_folder);
        Assert.IsNotNull(first);
        var asked = new TaskCompletionSource();
        first.ActivationRequested += () => asked.TrySetResult();
        Assert.IsNull(SingleInstance.TryAcquire(_folder.ToUpperInvariant() + "\\"));
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var other = SingleInstance.TryAcquire(Path.Combine(_folder, "other"));
        Assert.IsNotNull(other);
    }

    [TestMethod]
    public void AccountInUse_CannotBeDeletedByMistake()
    {
        using var db = Database.Open(DbFile);
        FirstRun.EnsureDefaults(db, "w", "a");
        Assert.ThrowsExactly<SqliteException>(() => db.Execute("DELETE FROM accounts"));
    }
}
