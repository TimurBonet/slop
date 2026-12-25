using Slop.Core.Common;

namespace Slop.Core.Speech;

/// <summary>The recording can be read after a speech model is downloaded.</summary>
public sealed class SpeechModelMissingException(string fileName)
    : UserException($"«{fileName}»: чтобы читать звук, скачайте модель распознавания речи.");
