namespace NixSharp;

/// <summary>A native value for heterogeneous options such as editor settings and JSON.</summary>
public sealed class NixData
{
    private NixData(NixExpr expression) => Expression = expression;

    public NixExpr Expression { get; }

    public static NixData Null { get; } = new(Nix.Null);

    public static implicit operator NixData(string value) => new(Nix.String(value));
    public static implicit operator NixData(bool value) => new(Nix.Bool(value));
    public static implicit operator NixData(long value) => new(Nix.Int(value));
    public static implicit operator NixData(double value) => new(Nix.Float(value));
    public static implicit operator NixData(Package package) => new(package.Expression);

    public static NixData List(params NixData[] values) =>
        new(Nix.List(values.Select(value => value.Expression)));

    public static NixData Map(IEnumerable<KeyValuePair<string, NixData>> entries) =>
        new(Nix.Attrs(entries.Select(entry => Nix.Bind(entry.Key, entry.Value.Expression))));

    /// <summary>Supply an expression whose value will be checked by Nix at evaluation time.</summary>
    public static NixData Deferred(NixExpr expression) =>
        new(expression ?? throw new ArgumentNullException(nameof(expression)));
}
