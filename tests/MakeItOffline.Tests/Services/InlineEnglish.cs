using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using MakeItOffline.Avalonia.Services;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace MakeItOffline.Tests.Services;

/// <summary>
/// Finds English text in C# code that no catalog has. A text is fine when a window can show it in every language:
/// it is read from the catalog, or <see cref="Loc.Shown"/> knows it (the <c>Saved.</c> texts). Logs, exceptions, terminal
/// output, patterns and values that are compared are not shown and are left alone.
/// </summary>
internal static class InlineEnglish
{
    // Two words next to each other. A name, a format, a path, an option or a unit has none.
    private static readonly Regex Words = new(@"(?<![\w%.\-/=\\])[A-Za-z][a-z'’]+ +\(?[A-Za-z][a-z'’]*(?![\w=/\\])", RegexOptions.Compiled);

    private static readonly Regex Sql = new(@"\b(SELECT|INSERT|UPDATE|DELETE|CREATE|PRAGMA|ALTER|WHERE|ORDER BY|SET)\b", RegexOptions.Compiled);

    // Calls whose text is logged, written to a terminal or file, compared, or a pattern
    private static readonly HashSet<string> NotShown =
    [
        "T", "F", "Debug", "Information", "Warning", "Error", "Verbose", "Fatal", "Write", "WriteLine", "Regex", "StartsWith",
        "EndsWith", "Contains", "IndexOf", "LastIndexOf", "Replace", "Split", "Equals", "Compare", "IsMatch", "Match", "Matches",
        "TrimStart", "TrimEnd", "GetProperty", "GetValue", "SetValue", "OpenSubKey", "Parse",
    ];

    // Objects whose methods write to a log or a terminal
    private static readonly Regex LogOrTerminal = new(@"(^|\.)_?(log|logger|terminal|console|toolOutput)\w*!?\??$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The line and the text of each one in <paramref name="code"/>.</summary>
    public static IEnumerable<(int Line, string Text)> Find(string code)
    {
        var tree = CSharpSyntaxTree.ParseText(code);
        foreach (var node in tree.GetRoot().DescendantNodes(node => node is not AttributeSyntax))
        {
            if (!IsText(node))
                continue;
            // A text put together with + is one text; its first part stands for it
            var whole = Whole(node);
            if (whole != node && whole.DescendantNodes().First(IsText) != node)
                continue;
            // The holes become numbers, which every text of ours takes in its places
            var text = Read(whole, "7");
            if (!Words.IsMatch(text) || Sql.IsMatch(text) || text.StartsWith('^') || IsNotShown(whole))
                continue;
            if (IsKnown(text) || IsKnown(text + "7") || IsKnown(text.TrimEnd('7')) || IsKnown(Read(whole, string.Empty)))
                continue;
            yield return (tree.GetLineSpan(node.Span).StartLinePosition.Line + 1, text);
        }
    }

    private static bool IsText(SyntaxNode node) =>
        node is InterpolatedStringExpressionSyntax || node.IsKind(SyntaxKind.StringLiteralExpression);

    private static bool IsKnown(string text) => SavedTexts.Translate(text.Trim(), everyLanguage: false) != null;

    private static SyntaxNode Whole(SyntaxNode text)
    {
        while (text.Parent is BinaryExpressionSyntax sum && sum.IsKind(SyntaxKind.AddExpression))
            text = sum;
        return text;
    }

    private static string Read(SyntaxNode node, string hole) => node switch
    {
        LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
        InterpolatedStringExpressionSyntax interpolated => string.Concat(interpolated.Contents.Select(part =>
            part is InterpolatedStringTextSyntax words ? words.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}") : hole)),
        BinaryExpressionSyntax sum when sum.IsKind(SyntaxKind.AddExpression) => Read(sum.Left, hole) + Read(sum.Right, hole),
        _ => hole
    };

    private static bool IsNotShown(SyntaxNode text)
    {
        for (var node = text; node.Parent is { } parent; node = parent)
        {
            switch (parent)
            {
                case BinaryExpressionSyntax compared when compared.IsKind(SyntaxKind.EqualsExpression) || compared.IsKind(SyntaxKind.NotEqualsExpression):
                case PatternSyntax:
                case CaseSwitchLabelSyntax:
                case ThrowStatementSyntax:
                case ThrowExpressionSyntax:
                case ObjectCreationExpressionSyntax made when made.Type.ToString().EndsWith("Exception", StringComparison.Ordinal):
                case ObjectCreationExpressionSyntax regex when regex.Type.ToString() == "Regex":
                    return true;
                case InvocationExpressionSyntax call when node is ArgumentListSyntax:
                    var name = call.Expression switch
                    {
                        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                        SimpleNameSyntax simple => simple.Identifier.ValueText,
                        _ => string.Empty
                    };
                    var owner = call.Expression is MemberAccessExpressionSyntax { Expression: var on } ? on.ToString()
                        : call.Parent is ConditionalAccessExpressionSyntax { Expression: var maybe } ? maybe.ToString() : string.Empty;
                    if (NotShown.Contains(name) || name.StartsWith("Log", StringComparison.Ordinal) || LogOrTerminal.IsMatch(owner))
                        return true;
                    break;
                case MemberDeclarationSyntax:
                    return false;
            }
        }

        return false;
    }
}
