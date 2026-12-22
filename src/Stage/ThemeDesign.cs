namespace Randomizer.Stage;

public sealed record AppearanceTheme(Guid Id, string Name, ThemeDesign Design);

public sealed record ThemeDesign(StageStyle Style, StageLayer[] Draw, StageLayer[] Intro, StageLayer[] Summary)
{
    internal static ThemeDesign BuiltIn(SceneTheme theme)
    {
        var draw = SceneDesign.BuiltIn(StageScene.Draw, theme);
        var intro = SceneDesign.BuiltIn(StageScene.Intro, theme);
        var summary = SceneDesign.BuiltIn(StageScene.Summary, theme);
        return new(draw.Style, draw.Layers, intro.Layers, summary.Layers);
    }

    public SceneDesign Scene(StageScene scene) => new(Style, scene switch
    {
        StageScene.Draw => Draw,
        StageScene.Intro => Intro,
        StageScene.Summary => Summary,
        _ => throw new ArgumentOutOfRangeException(nameof(scene))
    });

    internal ThemeDesign WithLayers(StageScene scene, StageLayer[] layers) => scene switch
    {
        StageScene.Draw => this with { Draw = layers },
        StageScene.Intro => this with { Intro = layers },
        StageScene.Summary => this with { Summary = layers },
        _ => throw new ArgumentOutOfRangeException(nameof(scene))
    };

    internal bool Matches(ThemeDesign other, bool ignoreIds)
    {
        static bool MatchLayers(StageLayer[] ours, StageLayer[] theirs, bool ignoreIds) => ignoreIds
            ? ours.Length == theirs.Length && ours.Zip(theirs, (a, b) => a == (b with { Id = a.Id })).All(match => match)
            : ours.SequenceEqual(theirs);
        return Style == other.Style && MatchLayers(Draw, other.Draw, ignoreIds) &&
            MatchLayers(Intro, other.Intro, ignoreIds) && MatchLayers(Summary, other.Summary, ignoreIds);
    }
}
