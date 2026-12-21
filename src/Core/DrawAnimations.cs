namespace Randomizer.Core;

public static class DrawAnimations
{
    public static IReadOnlyList<string> Text { get; } = Array.AsReadOnly(new[]
    {
        "Магнит",
        "Буквопад",
        "Шифр",
        "Неоновый сбой",
        "Лента имён",
        "Наплыв",
        "Печатная машинка",
        "Волна"
    });

    public static IReadOnlyList<string> Numeric { get; } = Array.AsReadOnly(new[]
    {
        "Перебор",
        "Барабаны",
        "По разрядам",
        "Перекидное табло"
    });
}
