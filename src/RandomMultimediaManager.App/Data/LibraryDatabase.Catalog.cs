using Microsoft.Data.Sqlite;
using RandomMultimediaManager.Core;

namespace RandomMultimediaManager.App.Data;

public sealed partial class LibraryDatabase
{
    public void SaveCategory(Category category) => Write(transaction => SaveCategory(transaction, category));

    private int SaveCategory(SqliteTransaction transaction, Category category)
    {
        string name = category.Name.Trim();
        if (name.Length is < 1 or > 100 || !Enum.IsDefined(category.MediaType))
            throw new ArgumentException("분류 이름 또는 타입이 올바르지 않습니다.");
        RequireDeletionCategoryWritable(transaction, category.Id);
        return Execute(transaction, """
            INSERT INTO Category VALUES($id,$name,$type,$enabled)
            ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name,
            MediaType=excluded.MediaType, IsEnabled=excluded.IsEnabled;
            """, ("$id", Id(category.Id)), ("$name", name),
            ("$type", category.MediaType.ToString()), ("$enabled", category.IsEnabled));
        // The composite FK rejects a type change even if registered items are Missing.
    }

    public CategorySource AddSource(CategorySource source)
    {
        ValidatePathPair(source.RootPath, source.RootPathKey);
        return Write(transaction => AddSource(transaction, source));
    }

    // The first folder and its new category must either both be visible or neither.
    internal CategorySource RegisterFolder(Guid? existingId, string name, MediaType type, WindowsPath folder, bool recursive)
    {
        var source = new CategorySource(Guid.NewGuid(), existingId ?? Guid.NewGuid(), folder.Path, folder.PathKey, recursive, true);
        ValidatePathPair(source.RootPath, source.RootPathKey);
        return Write(transaction =>
        {
            if (existingId is null)
                SaveCategory(transaction, new Category(source.CategoryId, name, type));
            else if (Scalar(transaction, "SELECT 1 FROM Category WHERE Id=$id AND IsEnabled=1;",
                         ("$id", Id(source.CategoryId))) is null)
                throw new InvalidOperationException("활성 분류를 선택하세요.");

            var stored = AddSource(transaction, source);
            if (!stored.IsEnabled)
                throw new InvalidOperationException("비활성 폴더입니다. 분류 관리에서 활성화하세요.");
            return stored;
        });
    }

    private CategorySource AddSource(SqliteTransaction transaction, CategorySource source)
    {
        RequireDeletionCategoryWritable(transaction, source.CategoryId);
        RequireDeletionPathWritable(source.RootPathKey, transaction);
        EnsureStorageRoot(transaction, source.RootPath);
        int inserted = Execute(transaction, """
            INSERT INTO CategorySource VALUES($id,$category,$path,$key,$recursive,$enabled)
            ON CONFLICT(CategoryId,RootPathKey) DO NOTHING;
            """, ("$id", Id(source.Id)), ("$category", Id(source.CategoryId)),
            ("$path", source.RootPath), ("$key", source.RootPathKey),
            ("$recursive", source.IncludeSubdirectories), ("$enabled", source.IsEnabled));
        if (inserted == 1)
        {
            var binding = RequireBinding(transaction, source.RootPath);
            if (binding.Revision > 0)
                WritePolicy(transaction, source.Id, SourceRefreshPolicy.DefaultFor(binding), onlyIfAbsent: true);
        }
        using var command = Command(transaction,
            "SELECT * FROM CategorySource WHERE CategoryId=$category AND RootPathKey=$key;",
            ("$category", Id(source.CategoryId)), ("$key", source.RootPathKey));
        using var reader = command.ExecuteReader();
        reader.Read();
        return ReadSource(reader);
    }
    public void UpdateSource(CategorySource source)
    {
        ValidatePathPair(source.RootPath, source.RootPathKey);
        Write(transaction =>
        {
            RequireDeletionCategoryWritable(transaction, source.CategoryId);
            RequireDeletionPathWritable(source.RootPathKey, transaction);
            EnsureStorageRoot(transaction, source.RootPath);
            using (var policyCommand = Command(transaction,
                "SELECT ScanOnStartup,RefreshMode,IntervalHours,LastCompletedAtUtc FROM SourceRefreshPolicy WHERE SourceId=$id;",
                ("$id", Id(source.Id))))
            using (var reader = policyCommand.ExecuteReader())
                if (reader.Read()) ReadPolicy(reader).Validate(RequireBinding(transaction, source.RootPath));
            RequireOne(Execute(transaction, """
                UPDATE CategorySource SET RootPath=$path, RootPathKey=$key,
                IncludeSubdirectories=$recursive, IsEnabled=$enabled WHERE Id=$id AND CategoryId=$category;
                """, ("$id", Id(source.Id)), ("$category", Id(source.CategoryId)),
                ("$path", source.RootPath), ("$key", source.RootPathKey),
                ("$recursive", source.IncludeSubdirectories), ("$enabled", source.IsEnabled)));
            return 0;
        });
    }
    public void RemoveSource(Guid sourceId) => Write(transaction =>
    {
        var category = Scalar(transaction, "SELECT CategoryId FROM CategorySource WHERE Id=$id;", ("$id", Id(sourceId))) as string;
        if (category is not null) RequireDeletionCategoryWritable(transaction, Guid.Parse(category));
        return Execute(transaction, "DELETE FROM CategorySource WHERE Id=$id;", ("$id", Id(sourceId)));
    });

    // T05 supplies only successfully observed records and explicitly confirmed missing IDs.
    // This method performs no scan, path discovery, or missing inference.
    public void ApplyObservedItems(IReadOnlyCollection<MediaItem> presentItems,
        IReadOnlyCollection<Guid> confirmedMissingIds)
    {
        foreach (var item in presentItems) ValidatePathPair(item.Path, item.PathKey);
        Write(transaction =>
        {
            foreach (var item in presentItems)
            {
                RequireDeletionPathWritable(item.PathKey, transaction);
                EnsureStorageRoot(transaction, item.Path);
                Execute(transaction, """
                    DELETE FROM PlaybackProgress WHERE MediaItemId IN
                    (SELECT Id FROM MediaItem WHERE CategoryId=$category AND PathKey=$key
                     AND (FileSize<>$size OR LastWriteTimeUtc<>$time));
                    INSERT INTO MediaItem(Id,CategoryId,MediaType,Path,PathKey,FileSize,LastWriteTimeUtc)
                    VALUES($id,$category,$type,$path,$key,$size,$time)
                    ON CONFLICT(CategoryId,PathKey) DO UPDATE SET Path=excluded.Path,
                    FileSize=excluded.FileSize, LastWriteTimeUtc=excluded.LastWriteTimeUtc, IsMissing=0;
                    """, ("$id", Id(item.Id)), ("$category", Id(item.CategoryId)),
                    ("$type", item.MediaType.ToString()), ("$path", item.Path), ("$key", item.PathKey),
                    ("$size", item.FileSize), ("$time", item.LastWriteTimeUtc));
            }
            foreach (var id in confirmedMissingIds)
            {
                RequireDeletionItemWritable(transaction, id);
                RequireOne(Execute(transaction, "UPDATE MediaItem SET IsMissing=1 WHERE Id=$id;", ("$id", Id(id))));
            }
            return 0;
        });
    }
    public void SetFavorite(Guid itemId, bool desiredValue) => Write(transaction =>
    {
        RequireDeletionItemWritable(transaction, itemId);
        RequireOne(Execute(transaction, "UPDATE MediaItem SET IsFavorite=$value WHERE Id=$id;",
            ("$id", Id(itemId)), ("$value", desiredValue))); return 0;
    });
    public void SetRandomExcluded(Guid itemId, bool desiredValue) => Write(transaction =>
    {
        RequireDeletionItemWritable(transaction, itemId);
        RequireOne(Execute(transaction, "UPDATE MediaItem SET IsRandomExcluded=$value WHERE Id=$id;",
            ("$id", Id(itemId)), ("$value", desiredValue))); return 0;
    });
    public void SaveSettings(AppSettings settings)
    {
        settings.Validate();
        Write(transaction =>
        {
            RequireOne(Execute(transaction,
                "UPDATE AppSettings SET HistoryExclusionDays=$days, ResumeMode=$mode WHERE Id=1;",
                ("$days", settings.HistoryExclusionDays), ("$mode", settings.ResumeMode.ToString())));
            return 0;
        });
    }

    // The complete Windows path/reparse validation belongs to T05. Storage requires canonical pairs.
    private static void ValidatePathPair(string path, string key)
    {
        if (string.IsNullOrWhiteSpace(path) || key != path.ToUpperInvariant()
            || WindowsPath.Normalize(path).Path != path)
            throw new ArgumentException("정규화된 경로와 PathKey가 필요합니다.");
    }
}
