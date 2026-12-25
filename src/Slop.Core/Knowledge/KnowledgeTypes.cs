namespace Slop.Core.Knowledge;

/// <param name="File">Path inside the knowledge folder.</param>
/// <param name="Heading">Headings above the fragment, if the document has them.</param>
public sealed record KnowledgeFragment(string File, string Heading, string Text);

/// <param name="Error">Why the file is not available to models; empty when all is well.</param>
public sealed record KnowledgeFile(string Path, long SizeBytes, DateTimeOffset ChangedAt, int Fragments, string Error);

public sealed record KnowledgeState(string Folder, string Activity, long IndexBytes, IReadOnlyList<KnowledgeFile> Files);
