namespace DeskZone.Core.Models;

public sealed record AddReferenceFailure(string Path, string Reason);

public sealed record AddReferencesResult(
    int Added,
    int MovedFromOtherCategories,
    int AlreadyInCategory,
    IReadOnlyList<AddReferenceFailure> Failures)
{
    public int Accepted => Added + MovedFromOtherCategories + AlreadyInCategory;
}

public sealed record MoveItemsResult(
    int Moved,
    IReadOnlyList<AddReferenceFailure> Failures,
    int Skipped = 0,
    IReadOnlyList<ManagedMoveRecord>? Moves = null,
    int NonUndoableMoved = 0)
{
    public IReadOnlyList<ManagedMoveRecord> UndoableMoves =>
        Moves ?? Array.Empty<ManagedMoveRecord>();
}

/// <summary>一次可逆的收纳移动：文件从 SourcePath 移到了 DestinationPath。</summary>
public sealed record ManagedMoveRecord(
    Guid ItemId,
    Guid CategoryId,
    string SourcePath,
    string DestinationPath);

public sealed record ManagedMoveUndoResult(
    int Restored,
    IReadOnlyList<AddReferenceFailure> Failures);

public enum DuplicateNameDecision
{
    Skip,
    Overwrite
}

public sealed record DuplicateNameConflict(
    string CategoryName,
    string SourcePath,
    string DestinationPath,
    bool SourceIsDirectory,
    bool DestinationIsDirectory);

public enum CategoryDeleteMode
{
    RejectIfNotEmpty,
    MoveItemsToCategory,
    MoveItemsToUnclassified
}
