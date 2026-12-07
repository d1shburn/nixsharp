using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NixSharp;

/// <summary>A native Nix expression. Construct expressions with the <see cref="Nix"/> factories.</summary>
public abstract record NixExpr
{
    private protected NixExpr() { }

    internal sealed record Literal(string Code) : NixExpr;
    internal sealed record Text(string Value) : NixExpr;
    internal sealed record Sequence(ImmutableArray<NixExpr> Items) : NixExpr;
    internal sealed record Set(ImmutableArray<NixBinding> Bindings) : NixExpr;
    internal sealed record Selection(NixExpr Target, ImmutableArray<string> Path) : NixExpr;
    internal sealed record Call(NixExpr Callee, NixExpr Argument) : NixExpr;
    internal sealed record Function(ImmutableArray<string> Parameters, bool Variadic, NixExpr Body, string? Alias) : NixExpr;
    internal sealed record NamedFunction(string Parameter, NixExpr Body) : NixExpr;
    internal sealed record Conditional(NixExpr Condition, NixExpr Then, NixExpr Else) : NixExpr;
    internal sealed record Negation(NixExpr Operand) : NixExpr;
    internal sealed record Interpolation(NixExpr Value, string Suffix) : NixExpr;
    internal sealed record RelativePath(string Value) : NixExpr;
    internal sealed record Native(string Code) : NixExpr;

    public NixExpr Select(params string[] path) => Nix.Select(this, path);
}

public sealed class NixBinding
{
    public NixBinding(IEnumerable<string> path, NixExpr value)
    {
        Path = Nix.AttributePath(path);
        Value = value ?? throw new ArgumentNullException(nameof(value));
    }

    public ImmutableArray<string> Path { get; }
    public NixExpr Value { get; }
}

/// <summary>Factories and deterministic rendering for native Nix expressions.</summary>
public static partial class Nix
{
    private static readonly HashSet<string> Reserved = new(
        ["if", "then", "else", "assert", "with", "let", "in", "rec", "inherit", "or", "true", "false", "null"],
        StringComparer.Ordinal);

    [GeneratedRegex(@"\A[a-zA-Z_][a-zA-Z0-9_'-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex(@"\A(?:[a-zA-Z0-9._+\-]+/)*[a-zA-Z0-9._+\-]+\z", RegexOptions.CultureInvariant)]
    private static partial Regex LiteralPathPattern();

    public static NixExpr String(string value) => new NixExpr.Text(Text(value));
    public static NixExpr Bool(bool value) => new NixExpr.Literal(value ? "true" : "false");
    public static NixExpr Int(long value) => new NixExpr.Literal(value switch
    {
        long.MinValue => "(-9223372036854775807 - 1)",
        < 0 => $"({value.ToString(CultureInfo.InvariantCulture)})",
        _ => value.ToString(CultureInfo.InvariantCulture)
    });

    public static NixExpr Float(double value)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Nix requires a finite floating point value.");
        }

        var literal = value.ToString("R", CultureInfo.InvariantCulture);
        if (!literal.Contains('.'))
        {
            var exponent = literal.IndexOf('E');
            literal = exponent < 0 ? literal + ".0" : literal.Insert(exponent, ".0");
        }

        return new NixExpr.Literal(literal.StartsWith('-') ? $"({literal})" : literal);
    }

    public static NixExpr Null { get; } = new NixExpr.Literal("null");
    public static NixExpr List(params IEnumerable<NixExpr> items) => new NixExpr.Sequence(Copy(items));
    public static NixExpr Attrs(params IEnumerable<NixBinding> bindings)
    {
        var entries = Copy(bindings).OrderBy(binding => RenderPath(binding.Path), StringComparer.Ordinal)
            .ToImmutableArray();
        var paths = entries.Select(binding => RenderPath(binding.Path)).ToHashSet(StringComparer.Ordinal);
        if (entries.Length != paths.Count)
        {
            var duplicate = entries.GroupBy(binding => RenderPath(binding.Path), StringComparer.Ordinal)
                .First(group => group.Count() > 1).Key;
            throw new ArgumentException($"Duplicate definition for '{duplicate}'.", nameof(bindings));
        }

        foreach (var binding in entries)
        {
            for (var length = 1; length < binding.Path.Length; length++)
            {
                var prefix = RenderPath(binding.Path[..length]);
                if (paths.Contains(prefix))
                {
                    throw new ArgumentException($"Definition '{RenderPath(binding.Path)}' overlaps '{prefix}'.", nameof(bindings));
                }
            }
        }
        return new NixExpr.Set(entries);
    }

    public static NixBinding Bind(string key, NixExpr value) => new([key], value);
    public static NixExpr Var(string name) => new NixExpr.Literal(Identifier(name));
    public static NixExpr Select(NixExpr target, params string[] path) =>
        new NixExpr.Selection(target ?? throw new ArgumentNullException(nameof(target)), AttributePath(path));
    public static NixExpr Apply(NixExpr function, NixExpr argument) =>
        new NixExpr.Call(function ?? throw new ArgumentNullException(nameof(function)),
            argument ?? throw new ArgumentNullException(nameof(argument)));

    public static NixExpr Lambda(IEnumerable<string> parameters, NixExpr body, bool variadic = false, string? alias = null)
    {
        var names = parameters.Select(Identifier).ToImmutableArray();
        if (names.Distinct(StringComparer.Ordinal).Count() != names.Length)
        {
            throw new ArgumentException("Duplicate function parameter.", nameof(parameters));
        }

        if (alias is not null && names.Contains(Identifier(alias)))
        {
            throw new ArgumentException("Alias duplicates a function parameter.", nameof(alias));
        }

        return new NixExpr.Function(names, variadic, body ?? throw new ArgumentNullException(nameof(body)), alias);
    }

    public static NixExpr Lambda(string parameter, NixExpr body) =>
        new NixExpr.NamedFunction(Identifier(parameter), body ?? throw new ArgumentNullException(nameof(body)));

    /// <summary>Defer a conditional to Nix evaluation.</summary>
    public static NixExpr If(NixExpr condition, NixExpr whenTrue, NixExpr whenFalse) =>
        new NixExpr.Conditional(condition ?? throw new ArgumentNullException(nameof(condition)),
            whenTrue ?? throw new ArgumentNullException(nameof(whenTrue)),
            whenFalse ?? throw new ArgumentNullException(nameof(whenFalse)));

    public static NixExpr Not(NixExpr operand) =>
        new NixExpr.Negation(operand ?? throw new ArgumentNullException(nameof(operand)));

    /// <summary>Interpolate a deferred value followed by literal text, preserving Nix string context.</summary>
    public static NixExpr Interpolate(NixExpr value, string suffix = "") =>
        new NixExpr.Interpolation(value ?? throw new ArgumentNullException(nameof(value)), Text(suffix));

    /// <summary>A path relative to the generated Nix file, written with forward slashes.</summary>
    public static NixExpr Path(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.StartsWith('/') || path.Contains('\\') || path.Contains(':'))
        {
            throw new ArgumentException("Use a relative path with forward slashes.", nameof(path));
        }

        return new NixExpr.RelativePath(Text(path));
    }

    /// <summary>Import an expression from a file relative to the generated Nix file.</summary>
    public static NixExpr Import(string path) => Apply(Var("import"), Path(path));

    /// <summary>Embed a trusted native Nix expression.</summary>
    public static NixExpr Raw(string code)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        return new NixExpr.Native(Text(code));
    }

    public static string Render(NixExpr expression)
    {
        var output = new StringBuilder();
        Write(output, expression, 0, grouped: false);
        return output.Append('\n').ToString();
    }

    internal static ImmutableArray<string> AttributePath(IEnumerable<string> path)
    {
        var parts = path.Select(Text).ToImmutableArray();
        return parts.IsEmpty ? throw new ArgumentException("Attribute path must contain a segment.") : parts;
    }

    private static ImmutableArray<T> Copy<T>(IEnumerable<T> items) where T : class =>
        items.Select(item => item ?? throw new ArgumentException("Expressions and bindings cannot be null."))
            .ToImmutableArray();

    private static string Text(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.Contains('\0'))
        {
            throw new ArgumentException("Nix source cannot contain NUL characters.", nameof(value));
        }

        return value;
    }

    private static bool IsIdentifier(string name) => IdentifierPattern().IsMatch(name) && !Reserved.Contains(name);

    private static string Identifier(string name) => IsIdentifier(Text(name))
        ? name
        : throw new ArgumentException($"Invalid Nix identifier: {name}");

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"")
        .Replace("${", "\\${").Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t") + "\"";

    private static string RenderPath(IEnumerable<string> parts) =>
        string.Join('.', parts.Select(part => IsIdentifier(part) ? part : Quote(part)));

    private static void Write(StringBuilder output, NixExpr expression, int depth, bool grouped)
    {
        switch (expression)
        {
            case NixExpr.Literal literal:
                output.Append(literal.Code);
                break;

            case NixExpr.Text text:
                output.Append(Quote(text.Value));
                break;

            case NixExpr.RelativePath path:
                var relative = path.Value.StartsWith("./", StringComparison.Ordinal) ? path.Value[2..] : path.Value;
                if (LiteralPathPattern().IsMatch(relative))
                {
                    if (!relative.StartsWith("../", StringComparison.Ordinal))
                    {
                        output.Append("./");
                    }

                    output.Append(relative);
                }
                else
                {
                    output.Append("(./. + ").Append(Quote("/" + path.Value)).Append(')');
                }
                break;

            case NixExpr.Native native:
                output.Append('(').Append(native.Code);
                // End a possible line comment before the closing parenthesis.
                if (native.Code.Contains('#'))
                {
                    output.Append('\n').Append(' ', depth * 2);
                }

                output.Append(')');
                break;

            case NixExpr.Selection selection:
                if (selection.Target is NixExpr.Literal literalTarget && IsIdentifier(literalTarget.Code))
                {
                    output.Append(literalTarget.Code);
                }
                else
                {
                    output.Append('(');
                    Write(output, selection.Target, depth, grouped: false);
                    output.Append(')');
                }
                output.Append('.').Append(RenderPath(selection.Path));
                break;

            case NixExpr.Call call:
                if (grouped)
                {
                    output.Append('(');
                }

                Write(output, call.Callee, depth, grouped: true);
                output.Append(' ');
                Write(output, call.Argument, depth, grouped: true);
                if (grouped)
                {
                    output.Append(')');
                }

                break;

            case NixExpr.Function function:
                if (grouped)
                {
                    output.Append('(');
                }

                var parameters = function.Variadic ? function.Parameters.Add("...") : function.Parameters;
                if (function.Alias is not null)
                {
                    output.Append(function.Alias).Append('@');
                }

                output.Append("{ ").AppendJoin(", ", parameters).Append(" }: ");
                Write(output, function.Body, depth, grouped: false);
                if (grouped)
                {
                    output.Append(')');
                }

                break;

            case NixExpr.NamedFunction function:
                if (grouped)
                {
                    output.Append('(');
                }

                output.Append(function.Parameter).Append(": ");
                Write(output, function.Body, depth, grouped: false);
                if (grouped)
                {
                    output.Append(')');
                }

                break;

            case NixExpr.Conditional conditional:
                if (grouped)
                {
                    output.Append('(');
                }

                output.Append("if ");
                Write(output, conditional.Condition, depth, grouped: true);
                output.Append(" then ");
                Write(output, conditional.Then, depth, grouped: true);
                output.Append(" else ");
                Write(output, conditional.Else, depth, grouped: true);
                if (grouped)
                {
                    output.Append(')');
                }

                break;


            case NixExpr.Negation negation:
                output.Append("(!");
                Write(output, negation.Operand, depth, grouped: true);
                output.Append(')');
                break;


            case NixExpr.Interpolation interpolation:
                output.Append("\"${");
                Write(output, interpolation.Value, depth, grouped: false);
                output.Append('}').Append(Quote(interpolation.Suffix).AsSpan(1));
                break;


            case NixExpr.Sequence list:
                output.Append('[');
                foreach (var item in list.Items)
                {
                    Indent(output, depth + 1);
                    Write(output, item, depth + 1, grouped: true);
                }
                if (!list.Items.IsEmpty)
                {
                    Indent(output, depth);
                }

                output.Append(']');
                break;

            case NixExpr.Set set:
                output.Append('{');
                foreach (var binding in set.Bindings)
                {
                    Indent(output, depth + 1);
                    output.Append(RenderPath(binding.Path)).Append(" = ");
                    Write(output, binding.Value, depth + 1, grouped: false);
                    output.Append(';');
                }
                if (!set.Bindings.IsEmpty)
                {
                    Indent(output, depth);
                }

                output.Append('}');
                break;

            default:
                throw new ArgumentException("Missing Nix expression.", nameof(expression));
        }
    }

    private static void Indent(StringBuilder output, int depth) => output.Append('\n').Append(' ', depth * 2);
}
