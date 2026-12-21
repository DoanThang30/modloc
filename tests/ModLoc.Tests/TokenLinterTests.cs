using ModLoc.Core.Linting;
using ModLoc.Core.Models;

namespace ModLoc.Tests;

public sealed class TokenLinterTests
{
    [Fact]
    public void ValidatePair_PassesWhenAllProtectedTokensArePreserved()
    {
        string source = "$COUNTRY|Y$ 获得了 §G+10%§! 政治点数 £pol_power 来自 [Root.GetName] @CHI\\n详情";
        string target = "$COUNTRY|Y$ gained §G+10%§! Political Power £pol_power from [Root.GetName] @CHI\\nDetails";

        IReadOnlyList<LintIssue> issues = TokenLinter.ValidatePair("test_key", source, target);
        Assert.Empty(issues);
    }

    [Fact]
    public void ValidatePair_DetectsMissingTokensUnbalancedColorsAndLeftoverCjk()
    {
        string source = "$COUNTRY$ 获得 §G+10%§! £pol_power 来自 [Root.GetName]";
        string broken = "Nation gained §G+10% from [Bad.Expr] 来自";

        IReadOnlyList<LintIssue> issues = TokenLinter.ValidatePair("broken_key", source, broken);
        string[] codes = issues.Select(i => i.Code).ToArray();

        Assert.Contains("MISSING_VARIABLE", codes);
        Assert.Contains("MISSING_BRACKET_EXPR", codes);
        Assert.Contains("EXTRA_BRACKET_EXPR", codes);
        Assert.Contains("MISSING_ICON", codes);
        Assert.Contains("UNBALANCED_COLOR_CODE", codes);
        Assert.Contains("STILL_CONTAINS_CJK", codes);
    }

    [Fact]
    public void LintDocument_FlagsMissingBomAndHeader()
    {
        LocalizationDocument doc = new(
            Header: "",
            Entries: [new LocalizationEntry("k1", 0, "Still 中文", LineNumber: 1)],
            HasUtf8Bom: false);

        IReadOnlyList<LintIssue> issues = TokenLinter.LintDocument(
            doc,
            requireUtf8Bom: true,
            checkUntranslatedCjk: true);

        string[] codes = issues.Select(i => i.Code).ToArray();
        Assert.Contains("MISSING_BOM", codes);
        Assert.Contains("MISSING_HEADER", codes);
        Assert.Contains("STILL_CONTAINS_CJK", codes);
    }
}
