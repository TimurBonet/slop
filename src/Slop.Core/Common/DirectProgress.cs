namespace Slop.Core.Common;

/// <summary>Reports at once and in order; the standard Progress may deliver an old value after a new one.</summary>
public sealed class DirectProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
