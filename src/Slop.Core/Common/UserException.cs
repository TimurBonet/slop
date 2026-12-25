namespace Slop.Core.Common;

/// <summary>An expected problem whose message is shown to the user as is.</summary>
public class UserException(string message, Exception? innerException = null) : Exception(message, innerException);
