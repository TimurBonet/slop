using System.Text.RegularExpressions;

namespace Slop.Core.Knowledge;

/// <summary>
/// Turns a question into the beginnings of its meaningful words: "договоров" and "договора" both become "договор".
/// </summary>
internal static partial class SearchTerms
{
    private const int MaxTerms = 24;
    private const int ShortestStem = 4;

    /// <summary>From long to short, so that the longest ending is removed.</summary>
    private static readonly string[] Endings =
    [
        "иями", "ями", "ами", "ого", "его", "ому", "ему", "ыми", "ими", "ешь", "ишь", "ете", "ите", "ием", "иях",
        "ах", "ях", "ов", "ев", "ей", "ой", "ий", "ый", "ая", "яя", "ое", "ее", "ые", "ие", "ия", "ию", "ии", "ую", "юю",
        "ом", "ем", "ам", "ям", "ть", "ет", "ют", "ут", "ит", "ат", "ят", "ла", "ло", "ли", "их", "ых", "им", "ым",
        "а", "я", "о", "е", "и", "ы", "у", "ю", "ь", "й", "л", "ing", "ed", "es", "s",
    ];

    private static readonly HashSet<string> Unimportant =
    [
        "без", "бы", "был", "была", "были", "было", "быть", "вам", "вас", "ваш", "весь", "вот", "все", "всего", "всех", "вы", "где",
        "да", "даже", "для", "до", "его", "ее", "если", "есть", "еще", "же", "за", "зачем", "здесь", "и", "из", "или", "им", "их",
        "как", "какая", "какие", "какой", "каком", "какую", "когда", "кто", "куда", "ли", "меня", "мне", "много", "можно", "мой", "мы",
        "на", "над", "нам", "нас", "наш", "не", "него", "нее", "нет", "ни", "них", "но", "ну", "о", "об", "она", "они", "оно", "он",
        "от", "очень", "по", "под", "при", "про", "расскажи", "напиши", "покажи", "найди", "скажи", "объясни", "с", "сколько", "со",
        "так", "такое", "также", "там", "тебе", "тебя", "то", "того", "тоже", "только", "том", "ты", "у", "уже", "чего", "чем", "что",
        "чтобы", "эта", "эти", "это", "этого", "этом", "этот", "я", "надо", "нужно", "пожалуйста", "привет", "спасибо",
        "a", "about", "an", "and", "are", "as", "at", "be", "by", "can", "do", "does", "for", "from", "how", "i", "in", "is", "it",
        "me", "my", "of", "on", "or", "please", "that", "the", "this", "to", "was", "what", "when", "where", "which", "who", "why",
        "with", "you", "your", "tell",
    ];

    public static IReadOnlyList<string> From(string text) =>
        Words().Matches(Normalize(text))
            .Select(match => match.Value)
            .Where(word => !Unimportant.Contains(word) && (word.Length > 1 || char.IsDigit(word[0])))
            .Select(StemOf)
            .Distinct()
            .Take(MaxTerms)
            .ToArray();

    /// <summary>People write "е" instead of "ё", so for the search they are the same letter.</summary>
    public static string Normalize(string text) => text.ToLowerInvariant().Replace('ё', 'е');

    private static string StemOf(string word)
    {
        var ending = Endings.FirstOrDefault(item => word.Length - item.Length >= ShortestStem && word.EndsWith(item, StringComparison.Ordinal));
        return ending == null ? word : word[..^ending.Length];
    }

    [GeneratedRegex(@"[\p{L}\p{Nd}]+")]
    private static partial Regex Words();
}
