using System.Text.Json;
using DeskZone.Core.Contracts;
using DeskZone.Core.Exceptions;
using DeskZone.Core.Models;

namespace DeskZone.Core.Services;

public sealed class DesktopItemService : IDesktopItemService
{
    private const int MaxDisplayNameLength = 260;
    private readonly IWorkspaceStore _store;
    private readonly string _managedStorageDirectory;
    private readonly IShortcutTargetResolver? _shortcutTargetResolver;

    public DesktopItemService(
        IWorkspaceStore store,
        string managedStorageDirectory,
        IShortcutTargetResolver? shortcutTargetResolver = null)
    {
        _store = store;
        _managedStorageDirectory = Path.GetFullPath(managedStorageDirectory);
        _shortcutTargetResolver = shortcutTargetResolver;
    }

    public async Task<IReadOnlyList<DesktopItem>> ListByCategoryAsync(Guid categoryId, CancellationToken cancellationToken = default)
    {
        _ = await RequireCategoryAsync(categoryId, cancellationToken);
        return await _store.GetItemsByCategoryAsync(categoryId, cancellationToken);
    }

    public Task<IReadOnlyList<RecentOpenedItem>> ListRecentlyOpenedAsync(
        int maximumCount = 15,
        CancellationToken cancellationToken = default) =>
        _store.GetRecentlyOpenedItemsAsync(Math.Max(maximumCount, 1), cancellationToken);

    public Task RecordOpenedAsync(DesktopItem item, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        return _store.RecordRecentlyOpenedItemAsync(
            new RecentOpenedItem(item.Id, item.ActivePath, item.DisplayName, item.ItemType, DateTimeOffset.UtcNow),
            cancellationToken);
    }

    public Task RemoveRecentlyOpenedItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        _store.RemoveRecentlyOpenedItemAsync(itemId, cancellationToken);

    public async Task<DesktopItem> RenameDisplayNameAsync(
        DesktopItem item,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(item);
        var normalizedName = NormalizeDisplayName(displayName);
        var storedItem = await _store.GetItemAsync(item.Id, cancellationToken)
            ?? throw new DeskZoneValidationException("要重命名的文件入口不存在或已被移除。");

        if (string.Equals(storedItem.DisplayName, normalizedName, StringComparison.Ordinal))
        {
            return storedItem;
        }

        var updated = storedItem with
        {
            DisplayName = normalizedName,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        await _store.UpdateItemAsync(updated, cancellationToken);
        await _store.UpdateRecentlyOpenedDisplayNameAsync(updated.Id, updated.DisplayName, cancellationToken);
        await LogAsync(
            OperationType.RenameFile,
            updated.ActivePath,
            null,
            new
            {
                itemId = updated.Id,
                oldDisplayName = storedItem.DisplayName,
                newDisplayName = updated.DisplayName,
                displayOnly = true
            },
            canUndo: false,
            cancellationToken);
        return updated;
    }

    public async Task<AddReferencesResult> AddReferencesAsync(Guid categoryId, IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        _ = await RequireCategoryAsync(categoryId, cancellationToken);

        var failures = new List<AddReferenceFailure>();
        var newItems = new List<DesktopItem>();
        var moved = 0;
        var already = 0;
        var nextOrder = await _store.GetNextItemOrderAsync(categoryId, cancellationToken);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawPath in paths ?? Array.Empty<string>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            string fullPath;
            try
            {
                fullPath = NormalizePath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                failures.Add(new AddReferenceFailure(rawPath, "路径格式无效。"));
                continue;
            }

            if (!seen.Add(fullPath))
            {
                continue;
            }

            var type = GetItemType(fullPath);
            if (type is null)
            {
                failures.Add(new AddReferenceFailure(fullPath, "文件、文件夹或快捷方式不存在。"));
                continue;
            }

            var existing = await _store.FindItemByOriginalPathAsync(fullPath, DesktopItemMode.Reference, cancellationToken);
            if (existing is not null)
            {
                if (existing.CategoryId == categoryId)
                {
                    already++;
                }
                else
                {
                    await _store.MoveItemsAsync(new[] { existing.Id }, categoryId, cancellationToken);
                    await LogAsync(
                        OperationType.MoveBetweenCategories,
                        existing.OriginalPath,
                        null,
                        new { itemId = existing.Id, fromCategoryId = existing.CategoryId, toCategoryId = categoryId },
                        canUndo: true,
                        cancellationToken);
                    moved++;
                }
                continue;
            }

            var now = DateTimeOffset.UtcNow;
            newItems.Add(new DesktopItem(
                Guid.NewGuid(),
                categoryId,
                DesktopItemMode.Reference,
                fullPath,
                null,
                GetDisplayName(fullPath),
                type.Value,
                nextOrder++,
                false,
                now,
                now));
        }

        if (newItems.Count > 0)
        {
            await _store.InsertItemsAsync(newItems, cancellationToken);
            foreach (var item in newItems)
            {
                await LogAsync(
                    OperationType.AddReference,
                    item.OriginalPath,
                    null,
                    new { itemId = item.Id, categoryId = item.CategoryId },
                    canUndo: true,
                    cancellationToken);
            }
        }

        return new AddReferencesResult(newItems.Count, moved, already, failures);
    }

    public async Task ReorderAsync(
        Guid categoryId,
        IReadOnlyList<Guid> orderedItemIds,
        CancellationToken cancellationToken = default)
    {
        _ = await RequireCategoryAsync(categoryId, cancellationToken);

        if (orderedItemIds.Count == 0)
        {
            return;
        }

        var orderedIds = orderedItemIds.ToArray();
        if (orderedIds.Distinct().Count() != orderedIds.Length)
        {
            throw new DeskZoneValidationException("项目排序失败：排序列表中包含重复项目。");
        }

        var items = await _store.GetItemsByCategoryAsync(categoryId, cancellationToken);
        var existingIds = items.Select(item => item.Id).ToHashSet();
        if (existingIds.Count != orderedIds.Length || orderedIds.Any(itemId => !existingIds.Contains(itemId)))
        {
            throw new DeskZoneValidationException("项目排序失败：分类内容已发生变化，请重试。");
        }

        await _store.ReorderItemsAsync(categoryId, orderedIds, cancellationToken);
    }

    public async Task<MoveItemsResult> MovePathsIntoCategoryAsync(
        Guid categoryId,
        IEnumerable<string> paths,
        CancellationToken cancellationToken = default,
        Func<DuplicateNameConflict, DuplicateNameDecision>? resolveConflict = null)
    {
        var category = await RequireCategoryAsync(categoryId, cancellationToken);

        var failures = new List<AddReferenceFailure>();
        var moves = new List<ManagedMoveRecord>();
        var moved = 0;
        var skipped = 0;
        var nonUndoableMoved = 0;
        var nextOrder = await _store.GetNextItemOrderAsync(categoryId, cancellationToken);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetDirectory = Path.Combine(_managedStorageDirectory, categoryId.ToString("N"));

        foreach (var rawPath in paths ?? Array.Empty<string>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            try
            {
                fullPath = NormalizePath(rawPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                failures.Add(new AddReferenceFailure(rawPath, "路径格式无效。"));
                continue;
            }

            if (!seen.Add(fullPath))
            {
                continue;
            }

            var itemType = GetItemType(fullPath);
            if (itemType is null)
            {
                failures.Add(new AddReferenceFailure(fullPath, "文件、文件夹或快捷方式不存在。"));
                continue;
            }

            if (IsInsideDirectory(fullPath, _managedStorageDirectory))
            {
                failures.Add(new AddReferenceFailure(fullPath, "该项目已经位于 DeskZone 的收纳目录中。"));
                continue;
            }

            var displayName = GetDisplayName(fullPath);
            var existing = await _store.FindItemByOriginalPathAsync(fullPath, DesktopItemMode.Reference, cancellationToken);
            var targetPath = string.Empty;
            var movedOnDisk = false;
            string? replacedBackupPath = null;
            Guid? undoableItemId = null;

            try
            {
                Directory.CreateDirectory(targetDirectory);
                targetPath = Path.Combine(targetDirectory, displayName);

                if (PathExists(targetPath))
                {
                    if (resolveConflict is null)
                    {
                        throw new IOException($"目标目录中已存在同名项目“{displayName}”，为避免覆盖或自动改名，未移动该项目。");
                    }

                    var sourceState = GetPathState(fullPath);
                    var targetState = GetPathState(targetPath);
                    var decision = resolveConflict(new DuplicateNameConflict(
                        category.Name,
                        fullPath,
                        targetPath,
                        Directory.Exists(fullPath),
                        Directory.Exists(targetPath)));
                    if (decision != DuplicateNameDecision.Overwrite)
                    {
                        skipped++;
                        continue;
                    }

                    replacedBackupPath = await ReplaceManagedPathAsync(
                        categoryId, fullPath, targetPath, itemType.Value, existing, nextOrder++,
                        sourceState, targetState, cancellationToken);
                }
                else
                {
                    await MovePathAsync(fullPath, targetPath, cancellationToken);
                    movedOnDisk = true;

                    var now = DateTimeOffset.UtcNow;
                    var movedItemId = existing?.Id ?? Guid.NewGuid();
                    if (existing is null)
                    {
                        await _store.InsertItemsAsync(
                            new[]
                            {
                                new DesktopItem(
                                    movedItemId, categoryId, DesktopItemMode.Managed,
                                    fullPath, targetPath, displayName, itemType.Value,
                                    nextOrder++, false, now, now)
                            },
                            cancellationToken);
                    }
                    else
                    {
                        var updated = existing with
                        {
                            CategoryId = categoryId,
                            ItemMode = DesktopItemMode.Managed,
                            ManagedPath = targetPath,
                            DisplayName = displayName,
                            ItemType = itemType.Value,
                            CustomOrder = existing.CategoryId == categoryId ? existing.CustomOrder : nextOrder++,
                            IsMissing = false,
                            UpdatedAt = now
                        };
                        await _store.UpdateItemAsync(updated, cancellationToken);
                    }

                    undoableItemId = movedItemId;
                }
            }
            catch (Exception ex)
            {
                if (movedOnDisk)
                {
                    await TryMovePathAsync(targetPath, fullPath, CancellationToken.None);
                }

                failures.Add(new AddReferenceFailure(fullPath, ex.Message));
                continue;
            }

            if (undoableItemId is Guid recordedItemId)
            {
                moves.Add(new ManagedMoveRecord(recordedItemId, categoryId, fullPath, targetPath));
            }
            else
            {
                // Replacements keep the old file in the overwrite backup; the
                // database row was rewritten, so this move is not reversible.
                nonUndoableMoved++;
            }

            try
            {
                await LogAsync(
                    OperationType.ManagedMove,
                    fullPath,
                    targetPath,
                    new { categoryId, itemType, replacedBackupPath },
                    canUndo: replacedBackupPath is null,
                    cancellationToken);
            }
            catch
            {
                // The file and database state are already consistent; logging must not undo the move.
            }

            moved++;
        }

        return new MoveItemsResult(moved, failures, skipped, moves, nonUndoableMoved);
    }

    public async Task<ManagedMoveUndoResult> UndoManagedMovesAsync(
        IReadOnlyList<ManagedMoveRecord> moves,
        CancellationToken cancellationToken = default)
    {
        var failures = new List<AddReferenceFailure>();
        var restored = 0;

        foreach (var move in moves ?? Array.Empty<ManagedMoveRecord>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            var item = await _store.GetItemAsync(move.ItemId, cancellationToken);
            if (item is null)
            {
                failures.Add(new AddReferenceFailure(move.SourcePath, "项目记录已不存在，无法撤销。"));
                continue;
            }

            if (!PathsEqual(item.ActivePath, move.DestinationPath))
            {
                failures.Add(new AddReferenceFailure(move.SourcePath, "项目已不在导入时的位置。"));
                continue;
            }

            if (!PathExists(move.DestinationPath))
            {
                failures.Add(new AddReferenceFailure(move.SourcePath, "收纳位置的文件已经不存在。"));
                continue;
            }

            if (PathExists(move.SourcePath))
            {
                failures.Add(new AddReferenceFailure(move.SourcePath, "桌面原位置已有同名项目。"));
                continue;
            }

            try
            {
                var parentDirectory = Path.GetDirectoryName(move.SourcePath);
                if (!string.IsNullOrEmpty(parentDirectory))
                {
                    Directory.CreateDirectory(parentDirectory);
                }

                await MovePathAsync(move.DestinationPath, move.SourcePath, cancellationToken);
                try
                {
                    await _store.DeleteItemsAsync(new[] { move.ItemId }, cancellationToken);
                }
                catch
                {
                    await TryMovePathAsync(move.SourcePath, move.DestinationPath, CancellationToken.None);
                    throw;
                }

                restored++;
            }
            catch (Exception ex)
            {
                failures.Add(new AddReferenceFailure(move.SourcePath, ex.Message));
            }
        }

        return new ManagedMoveUndoResult(restored, failures);
    }

    private async Task<string> ReplaceManagedPathAsync(
        Guid categoryId,
        string sourcePath,
        string targetPath,
        DesktopItemType sourceType,
        DesktopItem? sourceReference,
        int nextOrder,
        PathState sourceState,
        PathState targetState,
        CancellationToken cancellationToken)
    {
        if (!PathExists(sourcePath) || !PathExists(targetPath))
        {
            throw new IOException("来源或已有项目已发生变化，请重新操作。");
        }

        var allItems = new List<DesktopItem>();
        var categories = await _store.GetCategoriesAsync(includeSystem: true, cancellationToken: cancellationToken);
        foreach (var category in categories)
        {
            allItems.AddRange(await _store.GetItemsByCategoryAsync(category.Id, cancellationToken));
        }

        var exactItems = allItems.Where(item => IsSamePathForReplacement(item.ActivePath, targetPath)).ToArray();
        var nestedItems = Directory.Exists(targetPath)
            ? allItems.Where(item => IsDescendantPathForReplacement(item.ActivePath, targetPath)).ToArray()
            : Array.Empty<DesktopItem>();
        var primary = exactItems.FirstOrDefault(item => item.CategoryId == categoryId)
            ?? exactItems.FirstOrDefault()
            ?? sourceReference;
        var displayName = GetDisplayName(sourcePath);
        var now = DateTimeOffset.UtcNow;
        var backupDirectory = Path.Combine(
            _managedStorageDirectory,
            "覆盖备份",
            $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        var backupPath = Path.Combine(backupDirectory, GetDisplayName(targetPath));
        var updates = new List<DesktopItem>();
        var removedReferences = new List<Guid>();
        DesktopItem? inserted = null;

        foreach (var item in exactItems)
        {
            updates.Add(item with
            {
                CategoryId = item.Id == primary?.Id ? categoryId : item.CategoryId,
                ItemMode = DesktopItemMode.Managed,
                OriginalPath = sourcePath,
                ManagedPath = targetPath,
                DisplayName = displayName,
                ItemType = sourceType,
                CustomOrder = item.Id == primary?.Id && item.CategoryId != categoryId ? nextOrder : item.CustomOrder,
                IsMissing = false,
                UpdatedAt = now
            });
        }

        if (exactItems.Length == 0 && primary is not null)
        {
            updates.Add(primary with
            {
                CategoryId = categoryId,
                ItemMode = DesktopItemMode.Managed,
                OriginalPath = sourcePath,
                ManagedPath = targetPath,
                DisplayName = displayName,
                ItemType = sourceType,
                CustomOrder = primary.CategoryId == categoryId ? primary.CustomOrder : nextOrder,
                IsMissing = false,
                UpdatedAt = now
            });
        }
        else if (sourceReference is not null && sourceReference.Id != primary?.Id)
        {
            removedReferences.Add(sourceReference.Id);
        }

        if (primary is null)
        {
            inserted = new DesktopItem(
                Guid.NewGuid(), categoryId, DesktopItemMode.Managed, sourcePath, targetPath,
                displayName, sourceType, nextOrder, false, now, now);
        }

        // Independently tracked children of a replaced folder continue to point
        // to the preserved folder, instead of silently referring to new files.
        foreach (var item in nestedItems)
        {
            var preservedPath = Path.Combine(backupPath, Path.GetRelativePath(targetPath, item.ActivePath));
            updates.Add(item.ItemMode == DesktopItemMode.Managed
                ? item with { ManagedPath = preservedPath, UpdatedAt = now }
                : item with { OriginalPath = preservedPath, UpdatedAt = now });
        }

        var originalBackedUp = false;
        var sourceMoved = false;
        try
        {
            if (GetPathState(sourcePath) != sourceState || GetPathState(targetPath) != targetState)
            {
                throw new IOException("来源或已有项目在等待确认时发生变化，请重新操作");
            }
            Directory.CreateDirectory(backupDirectory);
            await MovePathAsync(targetPath, backupPath, cancellationToken);
            originalBackedUp = true;
            await MovePathAsync(sourcePath, targetPath, cancellationToken);
            sourceMoved = true;
            await _store.CommitItemReplacementAsync(inserted, updates, removedReferences, cancellationToken);
            return backupPath;
        }
        catch (Exception ex)
        {
            var recoveryIssues = new List<string>();
            if (sourceMoved)
            {
                try
                {
                    if (PathExists(sourcePath)) throw new IOException("来源位置已被占用");
                    await MovePathAsync(targetPath, sourcePath, CancellationToken.None);
                }
                catch (Exception rollbackEx)
                {
                    recoveryIssues.Add($"新项目未能移回桌面，可能位于“{targetPath}”：{rollbackEx.Message}");
                }
            }

            if (originalBackedUp)
            {
                try
                {
                    if (PathExists(targetPath)) throw new IOException("原位置已被占用");
                    await MovePathAsync(backupPath, targetPath, CancellationToken.None);
                }
                catch (Exception rollbackEx)
                {
                    recoveryIssues.Add($"原有项目保存在“{backupPath}”：{rollbackEx.Message}");
                }
            }

            if (recoveryIssues.Count > 0)
            {
                throw new IOException($"覆盖未完成：{ex.Message}。{string.Join("；", recoveryIssues)}", ex);
            }

            throw new IOException($"覆盖未完成，请检查来源和目标位置：{ex.Message}", ex);
        }
    }

    private readonly record struct PathState(FileAttributes Attributes, long? Length, DateTime CreatedUtc, DateTime ModifiedUtc);

    private static PathState GetPathState(string path)
    {
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) != 0)
        {
            var directory = new DirectoryInfo(path);
            return new PathState(attributes, null, directory.CreationTimeUtc, directory.LastWriteTimeUtc);
        }

        var file = new FileInfo(path);
        return new PathState(attributes, file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
    }

    private static bool IsSamePathForReplacement(string candidate, string target)
    {
        try { return PathsEqual(candidate, target); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    private static bool IsDescendantPathForReplacement(string candidate, string target)
    {
        try { return !PathsEqual(candidate, target) && IsInsideDirectory(candidate, target); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return false; }
    }

    public async Task<bool> ReplaceShortcutWithPathAsync(
        Guid existingItemId,
        string incomingPath,
        CancellationToken cancellationToken = default)
    {
        var existing = await _store.GetItemAsync(existingItemId, cancellationToken)
            ?? throw new DeskZoneValidationException("要替换的程序入口不存在或已被移除。");
        _ = await RequireCategoryAsync(existing.CategoryId, cancellationToken);

        if (existing.ItemType != DesktopItemType.Shortcut)
        {
            throw new DeskZoneValidationException("只能替换已有的程序快捷方式。");
        }

        var fullPath = NormalizePath(incomingPath);
        if (GetItemType(fullPath) != DesktopItemType.Shortcut)
        {
            throw new DeskZoneValidationException("要替换的程序快捷方式不存在或格式无效。");
        }

        if (PathsEqual(existing.ActivePath, fullPath))
        {
            throw new DeskZoneValidationException("该快捷方式已经位于当前入口中，无需替换。");
        }

        if (IsInsideDirectory(fullPath, _managedStorageDirectory))
        {
            throw new DeskZoneValidationException("不能将 DeskZone 收纳目录中的快捷方式再次作为替换来源。");
        }

        var targetDirectory = Path.Combine(_managedStorageDirectory, existing.CategoryId.ToString("N"));
        Directory.CreateDirectory(targetDirectory);

        var targetPath = existing.ItemMode == DesktopItemMode.Managed
            ? NormalizePath(existing.ActivePath)
            : GetDestinationPath(targetDirectory, GetDisplayName(fullPath));
        if (!IsInsideDirectory(targetPath, targetDirectory))
        {
            throw new DeskZoneValidationException("现有程序入口的收纳路径无效，无法安全替换。");
        }
        if (Directory.Exists(targetPath))
        {
            throw new DeskZoneValidationException("替换目标被同名文件夹占用，无法安全替换程序快捷方式。");
        }

        var stagedPath = Path.Combine(targetDirectory, $".deskzone-replace-{Guid.NewGuid():N}.tmp");
        var backupPath = Path.Combine(targetDirectory, $".deskzone-backup-{Guid.NewGuid():N}.tmp");
        var existingBackedUp = false;
        var replacementInstalled = false;

        try
        {
            File.Copy(fullPath, stagedPath, overwrite: false);

            if (PathExists(targetPath))
            {
                await MovePathAsync(targetPath, backupPath, cancellationToken);
                existingBackedUp = true;
            }

            await MovePathAsync(stagedPath, targetPath, cancellationToken);
            replacementInstalled = true;

            var updated = existing with
            {
                ItemMode = DesktopItemMode.Managed,
                OriginalPath = fullPath,
                ManagedPath = targetPath,
                DisplayName = GetDisplayName(fullPath),
                ItemType = DesktopItemType.Shortcut,
                IsMissing = false,
                UpdatedAt = DateTimeOffset.UtcNow
            };

            await _store.UpdateItemAsync(updated, cancellationToken);

            try
            {
                var incomingReference = await _store.FindItemByOriginalPathAsync(
                    fullPath,
                    DesktopItemMode.Reference,
                    cancellationToken);
                if (incomingReference is not null && incomingReference.Id != existing.Id)
                {
                    await _store.RemoveItemsAsync(new[] { incomingReference.Id }, cancellationToken);
                }
            }
            catch
            {
                // The normal missing-item cleanup can remove a stale reference if this cleanup fails.
            }

            try
            {
                var recentItems = await _store.GetRecentlyOpenedItemsAsync(500, cancellationToken);
                var recentItem = recentItems.FirstOrDefault(item => item.ItemId == existing.Id);
                if (recentItem is not null)
                {
                    await _store.RecordRecentlyOpenedItemAsync(
                        recentItem with
                        {
                            Path = updated.ActivePath,
                            DisplayName = updated.DisplayName,
                            ItemType = updated.ItemType
                        },
                        cancellationToken);
                }
            }
            catch
            {
                // A recent-item refresh must not undo a completed replacement.
            }

            try
            {
                if (existingBackedUp && File.Exists(backupPath))
                {
                    File.Delete(backupPath);
                }
            }
            catch
            {
                // Keep the backup if cleanup is temporarily unavailable.
            }

            try
            {
                await LogAsync(
                    OperationType.ManagedMove,
                    fullPath,
                    targetPath,
                    new { existingItemId, categoryId = existing.CategoryId, replacedShortcut = true },
                    canUndo: false,
                    cancellationToken);
            }
            catch
            {
                // The shortcut and database are already consistent; logging must not undo the replacement.
            }

            try
            {
                File.Delete(fullPath);
                return !File.Exists(fullPath);
            }
            catch
            {
                return false;
            }
        }
        catch
        {
            if (replacementInstalled && File.Exists(targetPath))
            {
                try
                {
                    File.Delete(targetPath);
                }
                catch
                {
                    // The database update failed; preserve the backup for recovery if rollback is blocked.
                }
            }

            if (existingBackedUp && File.Exists(backupPath) && !File.Exists(targetPath))
            {
                await TryMovePathAsync(backupPath, targetPath, CancellationToken.None);
            }

            throw;
        }
        finally
        {
            if (File.Exists(stagedPath))
            {
                try
                {
                    File.Delete(stagedPath);
                }
                catch
                {
                    // Staging cleanup is best-effort and does not change the item's state.
                }
            }
        }
    }

    public async Task MoveItemToDirectoryAsync(
        Guid itemId,
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        var item = await _store.GetItemAsync(itemId, cancellationToken)
            ?? throw new DeskZoneValidationException("要移动的文件入口不存在或已被移除。");

        var sourcePath = NormalizePath(item.ActivePath);
        var destinationRoot = Path.GetFullPath(destinationDirectory);
        Directory.CreateDirectory(destinationRoot);

        var sourceName = GetDisplayName(sourcePath);
        var targetPath = Path.Combine(destinationRoot, sourceName);
        var sourceExists = PathExists(sourcePath);
        var samePath = PathsEqual(sourcePath, targetPath);
        if (sourceExists && !samePath && PathExists(targetPath))
        {
            throw new IOException($"桌面上已存在同名项目“{sourceName}”，为避免覆盖或改名，未移动该项目。请先处理现有项目后重试。");
        }

        var movedOnDisk = false;
        try
        {
            if (sourceExists && !samePath)
            {
                await MovePathAsync(sourcePath, targetPath, cancellationToken);
                movedOnDisk = true;
            }
            else if (!sourceExists && !PathExists(targetPath))
            {
                throw new FileNotFoundException("原项目已经不存在，无法移动到桌面。", sourcePath);
            }

            await _store.DeleteItemsAsync(new[] { item.Id }, cancellationToken);
        }
        catch
        {
            if (movedOnDisk)
            {
                await TryMovePathAsync(targetPath, sourcePath, CancellationToken.None);
            }

            throw;
        }

        try
        {
            await LogAsync(
                OperationType.ManagedMove,
                sourcePath,
                targetPath,
                new { itemId, destination = destinationRoot },
                canUndo: true,
                cancellationToken);
        }
        catch
        {
            // The file and database state are already consistent; logging must not undo the move.
        }
    }

    public async Task MoveToCategoryAsync(IReadOnlyCollection<Guid> itemIds, Guid targetCategoryId, CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return;
        }

        _ = await RequireCategoryAsync(targetCategoryId, cancellationToken);
        var uniqueIds = itemIds.Distinct().ToArray();
        var before = new List<DesktopItem>(uniqueIds.Length);
        foreach (var id in uniqueIds)
        {
            var item = await _store.GetItemAsync(id, cancellationToken)
                ?? throw new DeskZoneValidationException("要移动的文件入口不存在或已被移除。");
            before.Add(item);
        }

        await _store.MoveItemsAsync(uniqueIds, targetCategoryId, cancellationToken);
        foreach (var item in before.Where(x => x.CategoryId != targetCategoryId))
        {
            await LogAsync(
                OperationType.MoveBetweenCategories,
                item.ActivePath,
                null,
                new { itemId = item.Id, fromCategoryId = item.CategoryId, toCategoryId = targetCategoryId },
                canUndo: true,
                cancellationToken);
        }
    }

    public async Task RemoveReferencesAsync(IReadOnlyCollection<Guid> itemIds, CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return;
        }

        var uniqueIds = itemIds.Distinct().ToArray();
        var items = new List<DesktopItem>(uniqueIds.Length);
        foreach (var id in uniqueIds)
        {
            var item = await _store.GetItemAsync(id, cancellationToken);
            if (item is null)
            {
                continue;
            }

            if (item.ItemMode == DesktopItemMode.Managed)
            {
                throw new DeskZoneValidationException("收纳模式文件不能直接作为普通引用移除；请先执行安全解除收纳流程。");
            }
            items.Add(item);
        }

        await _store.RemoveItemsAsync(items.Select(x => x.Id).ToArray(), cancellationToken);
        foreach (var item in items)
        {
            await LogAsync(
                OperationType.RemoveReference,
                item.OriginalPath,
                null,
                new { itemId = item.Id, categoryId = item.CategoryId, snapshot = item },
                canUndo: true,
                cancellationToken);
        }
    }

    public async Task<int> RemoveMissingItemsAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return 0;
        }

        var missingItems = new List<DesktopItem>(itemIds.Count);
        foreach (var itemId in itemIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = await _store.GetItemAsync(itemId, cancellationToken);
            if (item is not null && IsItemDefinitelyMissing(item))
            {
                missingItems.Add(item);
            }
        }

        if (missingItems.Count == 0)
        {
            return 0;
        }

        // Delete only DeskZone references and recent-history rows. Neither the
        // shortcut file nor its (already missing) target is touched here.
        await _store.DeleteItemsAsync(missingItems.Select(item => item.Id).ToArray(), cancellationToken);
        foreach (var item in missingItems)
        {
            try
            {
                await LogAsync(
                    OperationType.ForgetMissingItem,
                    item.ActivePath,
                    null,
                    new { itemId = item.Id, categoryId = item.CategoryId, snapshot = item },
                    canUndo: false,
                    cancellationToken);
            }
            catch
            {
                // A log failure must not leave a deleted item visible in the UI.
            }
        }

        return missingItems.Count;
    }

    public async Task<int> RefreshMissingStateAsync(Guid categoryId, CancellationToken cancellationToken = default)
    {
        var items = await _store.GetItemsByCategoryAsync(categoryId, cancellationToken);
        var changed = 0;
        var now = DateTimeOffset.UtcNow;
        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exists = File.Exists(item.ActivePath) || Directory.Exists(item.ActivePath);
            if (item.IsMissing == !exists)
            {
                continue;
            }

            await _store.SetItemMissingStateAsync(item.Id, !exists, now, cancellationToken);
            changed++;
        }
        return changed;
    }

    private async Task<Category> RequireCategoryAsync(Guid categoryId, CancellationToken cancellationToken) =>
        await _store.GetCategoryAsync(categoryId, cancellationToken)
        ?? throw new DeskZoneValidationException("目标分类不存在或已删除。");

    private async Task LogAsync(
        OperationType type,
        string? sourcePath,
        string? destinationPath,
        object metadata,
        bool canUndo,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        await _store.AppendOperationAsync(new OperationLog(
            Guid.NewGuid(),
            type,
            sourcePath,
            destinationPath,
            JsonSerializer.Serialize(metadata),
            OperationStatus.Succeeded,
            canUndo,
            now,
            now), cancellationToken);
    }

    private static string NormalizePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Path is empty.", nameof(path));
        }
        return Path.GetFullPath(path.Trim().Trim('"'));
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static bool IsPathDefinitelyMissing(string path)
    {
        string? root;
        try
        {
            root = Path.GetPathRoot(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            return false;
        }

        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // An inaccessible path is not proof that the user's item was deleted.
            return false;
        }
    }

    private bool IsItemDefinitelyMissing(DesktopItem item)
    {
        if (IsPathDefinitelyMissing(item.ActivePath))
        {
            return true;
        }

        return item.ItemType == DesktopItemType.Shortcut &&
               _shortcutTargetResolver is not null &&
               _shortcutTargetResolver.TryResolveTarget(item.ActivePath, out var targetPath) &&
               IsPathDefinitelyMissing(targetPath);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            StringComparison.OrdinalIgnoreCase);

    private static bool IsInsideDirectory(string path, string directory)
    {
        var normalizedPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var normalizedDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        return PathsEqual(normalizedPath, normalizedDirectory) ||
               normalizedPath.StartsWith(normalizedDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string GetDestinationPath(string directory, string displayName)
    {
        var candidate = Path.Combine(directory, displayName);
        if (PathExists(candidate))
        {
            throw new IOException($"目标目录中已存在同名项目“{displayName}”，为避免覆盖或自动改名，未移动该项目。");
        }

        return candidate;
    }

    private static async Task MovePathAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!PathExists(sourcePath))
        {
            throw new FileNotFoundException("要移动的项目已经不存在。", sourcePath);
        }

        if (PathExists(destinationPath))
        {
            throw new IOException($"目标位置已存在同名项目：“{destinationPath}”。");
        }

        if (!IsCrossVolume(sourcePath, destinationPath))
        {
            MovePathOnSameVolume(sourcePath, destinationPath);
            return;
        }

        // Cross-volume directory moves are not supported by Directory.Move and
        // large file copies block the caller. Run the copy/delete fallback on a
        // worker thread so the panel remains responsive.
        await Task.Run(
            () => MoveAcrossVolumes(sourcePath, destinationPath, cancellationToken),
            cancellationToken);
    }

    private static void MovePathOnSameVolume(string sourcePath, string destinationPath)
    {
        if (Directory.Exists(sourcePath))
        {
            Directory.Move(sourcePath, destinationPath);
        }
        else
        {
            File.Move(sourcePath, destinationPath);
        }
    }

    private static void MoveAcrossVolumes(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(sourcePath))
        {
            var stagingPath = destinationPath + ".dz-moving-" + Guid.NewGuid().ToString("N");
            try
            {
                CopyDirectoryAcrossVolumes(sourcePath, stagingPath, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                Directory.Move(stagingPath, destinationPath);
            }
            catch
            {
                TryDeletePath(stagingPath);
                throw;
            }

            try
            {
                ClearReadOnlyAttributes(sourcePath);
                Directory.Delete(sourcePath, recursive: true);
            }
            catch (Exception ex)
            {
                throw new IOException(
                    $"已复制到目标位置，但无法删除源文件夹“{sourcePath}”。请手动删除源位置后重试。",
                    ex);
            }

            return;
        }

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("要移动的项目已经不存在。", sourcePath);
        }

        var fileStagingPath = destinationPath + ".dz-moving-" + Guid.NewGuid().ToString("N");
        try
        {
            File.Copy(sourcePath, fileStagingPath, overwrite: false);
            CopyFileMetadata(sourcePath, fileStagingPath);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(fileStagingPath, destinationPath);
        }
        catch
        {
            TryDeletePath(fileStagingPath);
            throw;
        }

        try
        {
            ClearReadOnlyAttributes(sourcePath);
            File.Delete(sourcePath);
        }
        catch (Exception ex)
        {
            throw new IOException(
                $"已复制到目标位置，但无法删除源文件“{sourcePath}”。请手动删除源位置后重试。",
                ex);
        }
    }

    private static void CopyDirectoryAcrossVolumes(
        string sourceDirectory,
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var sourceInfo = new DirectoryInfo(sourceDirectory);
        if ((sourceInfo.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new NotSupportedException(
                $"目录“{sourceDirectory}”包含符号链接或联接点，暂不支持跨盘移动。");
        }

        Directory.CreateDirectory(destinationDirectory);
        foreach (var file in sourceInfo.EnumerateFiles())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new NotSupportedException(
                    $"文件“{file.FullName}”是符号链接，暂不支持跨盘移动。");
            }

            var targetPath = Path.Combine(destinationDirectory, file.Name);
            File.Copy(file.FullName, targetPath, overwrite: false);
            CopyFileMetadata(file.FullName, targetPath);
        }

        foreach (var directory in sourceInfo.EnumerateDirectories())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CopyDirectoryAcrossVolumes(
                directory.FullName,
                Path.Combine(destinationDirectory, directory.Name),
                cancellationToken);
        }

        try
        {
            Directory.SetCreationTimeUtc(destinationDirectory, sourceInfo.CreationTimeUtc);
            Directory.SetLastWriteTimeUtc(destinationDirectory, sourceInfo.LastWriteTimeUtc);
            File.SetAttributes(destinationDirectory, sourceInfo.Attributes & ~FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // Metadata preservation is best effort; the data copy already succeeded.
        }
    }

    private static void CopyFileMetadata(string sourcePath, string destinationPath)
    {
        try
        {
            File.SetCreationTimeUtc(destinationPath, File.GetCreationTimeUtc(sourcePath));
            File.SetLastWriteTimeUtc(destinationPath, File.GetLastWriteTimeUtc(sourcePath));
            File.SetAttributes(
                destinationPath,
                File.GetAttributes(sourcePath) & ~FileAttributes.ReparsePoint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            // Metadata preservation is best effort; the content copy already succeeded.
        }
    }

    private static void ClearReadOnlyAttributes(string path)
    {
        try
        {
            var attributes = File.GetAttributes(path);
            if ((attributes & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path))
                {
                    ClearReadOnlyAttributes(child);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The subsequent delete reports the actionable failure.
        }
    }

    private static bool IsCrossVolume(string sourcePath, string destinationPath)
    {
        try
        {
            var sourceRoot = Path.GetPathRoot(Path.GetFullPath(sourcePath));
            var destinationRoot = Path.GetPathRoot(Path.GetFullPath(destinationPath));
            return !string.IsNullOrWhiteSpace(sourceRoot) &&
                   !string.IsNullOrWhiteSpace(destinationRoot) &&
                   !string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                ClearReadOnlyAttributes(path);
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of a partial cross-volume copy.
        }
    }

    private static async Task TryMovePathAsync(
        string sourcePath,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        try
        {
            if (PathExists(sourcePath) && !PathExists(destinationPath))
            {
                await MovePathAsync(sourcePath, destinationPath, cancellationToken);
            }
        }
        catch
        {
            // Best effort rollback; the caller still reports the original failure.
        }
    }

    private static DesktopItemType? GetItemType(string fullPath)
    {
        if (Directory.Exists(fullPath))
        {
            return DesktopItemType.Folder;
        }
        if (!File.Exists(fullPath))
        {
            return null;
        }
        return string.Equals(Path.GetExtension(fullPath), ".lnk", StringComparison.OrdinalIgnoreCase)
            ? DesktopItemType.Shortcut
            : DesktopItemType.File;
    }

    private static string GetDisplayName(string fullPath)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(fullPath);
        var name = Path.GetFileName(trimmed);
        return string.IsNullOrWhiteSpace(name) ? trimmed : name;
    }

    private static string NormalizeDisplayName(string displayName)
    {
        var result = (displayName ?? string.Empty).Trim();
        if (result.Length == 0)
        {
            throw new DeskZoneValidationException("显示名称不能为空。");
        }

        if (result.Length > MaxDisplayNameLength)
        {
            throw new DeskZoneValidationException($"显示名称不能超过 {MaxDisplayNameLength} 个字符。");
        }

        if (result.Any(char.IsControl))
        {
            throw new DeskZoneValidationException("显示名称不能包含换行或控制字符。");
        }

        return result;
    }
}
