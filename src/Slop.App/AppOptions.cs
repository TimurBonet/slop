using System.IO;

namespace Slop.App;

/// <summary>Command line of the app. A usual start has none of these arguments.</summary>
/// <param name="KnowledgeFolder">Used until the user chooses another folder.</param>
/// <param name="IsSetupRequested">The user asked the installer to set up Ollama too.</param>
/// <param name="SearchesForOllama">False only in checks: the app behaves as on a computer without Ollama.</param>
public sealed record AppOptions(string DataFolder, string KnowledgeFolder, bool IsSetupRequested, bool SearchesForOllama)
{
    private const string DataFolderArgument = "--data-dir=";
    private const string SetupArgument = "--setup-ollama";
    private const string NoSearchArgument = "--assume-no-ollama";
    private const string KnowledgeFolderName = "SLOP Knowledge";

    public static AppOptions Parse(string[] arguments)
    {
        var dataArgument = arguments.FirstOrDefault(item => item.StartsWith(DataFolderArgument, StringComparison.Ordinal));
        var isUsualFolder = dataArgument == null;
        var dataFolder = dataArgument == null
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SLOP")
            : Path.GetFullPath(dataArgument[DataFolderArgument.Length..]);

        // Notes are the user's own documents, so they live where the user can see them.
        var knowledgeParent = isUsualFolder ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : dataFolder;
        return new AppOptions(
            dataFolder,
            Path.Combine(knowledgeParent, KnowledgeFolderName),
            arguments.Contains(SetupArgument),
            !arguments.Contains(NoSearchArgument));
    }
}
