using VoiceFlow.Recognition;

namespace VoiceFlow.Core.Tests;

public class TranscriptTextTests
{
    [Theory]
    [InlineData("(音楽)")]
    [InlineData("[音楽]")]
    [InlineData("（拍手）")]
    [InlineData("［音楽］")]
    [InlineData("*笑い*")]
    [InlineData("  (音)  ")]
    [InlineData("(音楽)(音楽)(音楽)")]
    [InlineData("(音楽) [拍手]  *laughs*")]
    [InlineData("(Music playing)")]
    public void Text_made_of_annotations_only_holds_no_dictation(string text) =>
        Assert.True(TranscriptText.IsAnnotationOnly(text));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("公園を散歩します。")]
    [InlineData("(音楽) 公園を散歩します。")]
    [InlineData("公園を散歩します。(拍手)")]
    [InlineData("明日(金曜日)の会議")]
    [InlineData("(音楽")]
    [InlineData("音楽)")]
    [InlineData("(音楽]")]
    [InlineData("*")]
    [InlineData("(音楽)。")]
    public void Anything_else_is_kept_as_text(string text) =>
        Assert.False(TranscriptText.IsAnnotationOnly(text));
}
