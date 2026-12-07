using System.Collections.Immutable;

namespace NixSharp;

/// <summary>A typed NixOS or Home Manager option and its native attribute path.</summary>
public sealed class Option<T>
{
    private readonly Func<T, NixExpr> encode;

    public Option(IEnumerable<string> path, Func<T, NixExpr> encode)
    {
        Path = Nix.AttributePath(path);
        this.encode = encode ?? throw new ArgumentNullException(nameof(encode));
    }

    public ImmutableArray<string> Path { get; }

    /// <summary>Read this option from the merged Nix module configuration during evaluation.</summary>
    public NixValue<T> Reference => new(Nix.Select(NixScope.Config, Path.ToArray()));

    public NixValue<T> Value(T value) => new(encode(value));

    /// <summary>Use a deferred expression whose type is checked by Nix at evaluation time.</summary>
    public NixValue<T> Expression(NixExpr expression) => new(expression);

    public NixExpr Define(T value) => Define(Value(value));

    public NixExpr Define(NixValue<T> value) =>
        Nix.Attrs(new NixBinding(Path, value.Expression));
}

/// <summary>A Nix expression associated with a C# option value type.</summary>
public sealed class NixValue<T>
{
    internal NixValue(NixExpr expression) =>
        Expression = expression ?? throw new ArgumentNullException(nameof(expression));

    public NixExpr Expression { get; }

    public NixValue<T> Default() => new(NixModule.MkDefault(Expression));
    public NixValue<T> Force() => new(NixModule.MkForce(Expression));
    public NixValue<T> Override(long priority) => new(NixModule.MkOverride(priority, Expression));
}

/// <summary>Encoders for the option types covered by the MVP and metadata generator.</summary>
public static class OptionTypes
{
    public static Option<bool> Bool(params string[] path) => new(path, Nix.Bool);
    public static Option<NixData> Data(params string[] path) => new(path, value => value.Expression);
    public static Option<string> String(params string[] path) => new(path, Nix.String);
    public static Option<string> NonEmptyString(params string[] path) => new(path, value =>
    {
        ArgumentException.ThrowIfNullOrEmpty(value);
        return Nix.String(value);
    });
    public static Option<long> Int(params string[] path) => new(path, Nix.Int);
    public static Option<ushort> UInt16(params string[] path) => new(path, value => Nix.Int(value));

    /// <summary>A signed integer with inclusive bounds.</summary>
    public static Option<long> IntRange(long minimum, long maximum, params string[] path)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minimum, maximum);
        return new(path, value =>
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, minimum);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, maximum);
            return Nix.Int(value);
        });
    }

    /// <summary>Allow a value type option to emit native Nix null.</summary>
    public static Option<T?> NullableValue<T>(Option<T> option) where T : struct =>
        new(option.Path, value => value.HasValue ? option.Value(value.Value).Expression : Nix.Null);

    /// <summary>Allow a reference type option to emit native Nix null.</summary>
    public static Option<T?> NullableReference<T>(Option<T> option) where T : class =>
        new(option.Path, value => value is null ? Nix.Null : option.Value(value).Expression);

    /// <summary>An attribute set whose values use the given option's encoder.</summary>
    public static Option<IReadOnlyDictionary<string, T>> Attrs<T>(Option<T> element) =>
        new(element.Path, values => Nix.Attrs(values.Select(pair =>
            Nix.Bind(pair.Key, element.Value(pair.Value).Expression))));

    /// <summary>A list whose elements use the given option's encoder.</summary>
    public static Option<IReadOnlyList<T>> ListOf<T>(Option<T> element) =>
        new(element.Path, values => Nix.List(values.Select(value => element.Value(value).Expression)));

    /// <summary>A list with at least one element.</summary>
    public static Option<IReadOnlyList<T>> NonEmptyListOf<T>(Option<T> element) =>
        new(element.Path, values =>
        {
            ArgumentNullException.ThrowIfNull(values);
            if (values.Count == 0)
            {
                throw new ArgumentException("Expected a non-empty list.", nameof(values));
            }

            return Nix.List(values.Select(value => element.Value(value).Expression));
        });

    /// <summary>An absolute path supplied as a Nix string.</summary>
    public static Option<string> AbsolutePath(params string[] path) => new(path, value =>
    {
        ArgumentNullException.ThrowIfNull(value);
        if (!value.StartsWith('/'))
        {
            throw new ArgumentException("Expected an absolute Unix path.", nameof(value));
        }

        return Nix.String(value);
    });

    public static Option<Package> Package(params string[] path) => new(path, package => package.Expression);
    public static Option<IReadOnlyList<string>> Strings(params string[] path) =>
        new(path, values => Nix.List(values.Select(Nix.String)));
    public static Option<IReadOnlyList<Package>> Packages(params string[] path) =>
        new(path, values => Nix.List(values.Select(package => package.Expression)));
    public static Option<IReadOnlyList<ushort>> UInt16s(params string[] path) =>
        new(path, values => Nix.List(values.Select(value => Nix.Int(value))));
}

/// <summary>A symbolic reference to a derivation in the current package set.</summary>
public sealed class Package
{
    private Package(NixExpr expression) => Expression = expression;

    public NixExpr Expression { get; }

    public static Package From(params string[] path) => new(Nix.Select(NixScope.Pkgs, path));

    /// <summary>Refer to a derivation selected by a deferred Nix expression.</summary>
    public static Package FromExpression(NixExpr expression) =>
        new(expression ?? throw new ArgumentNullException(nameof(expression)));
}

/// <summary>Common options for bootstrapping a configuration before generating a catalog.</summary>
public static class NixOs
{
    public static class Networking
    {
        /// <summary>The network hostname.</summary>
        public static Option<string> HostName { get; } = OptionTypes.String("networking", "hostName");

        /// <summary>Whether to use DHCP by default for network interfaces.</summary>
        public static Option<bool> UseDhcp { get; } = OptionTypes.Bool("networking", "useDHCP");
    }

    public static class Services
    {
        public static class OpenSsh
        {
            /// <summary>Whether to enable the OpenSSH server.</summary>
            public static Option<bool> Enable { get; } = OptionTypes.Bool("services", "openssh", "enable");
        }
    }

    public static class Environment
    {
        /// <summary>Packages available to all users.</summary>
        public static Option<IReadOnlyList<Package>> SystemPackages { get; } =
            OptionTypes.Packages("environment", "systemPackages");
    }

    public static class System
    {
        /// <summary>The compatibility version for stateful system services.</summary>
        public static Option<string> StateVersion { get; } = OptionTypes.String("system", "stateVersion");
    }
}

/// <summary>Home Manager options for user modules.</summary>
public static class Home
{
    /// <summary>The account associated with a standalone Home Manager profile.</summary>
    public static Option<string> UserName { get; } = OptionTypes.String("home", "username");

    /// <summary>The absolute path to the standalone user's home directory.</summary>
    public static Option<string> HomeDirectory { get; } = OptionTypes.AbsolutePath("home", "homeDirectory");

    /// <summary>The compatibility version for stateful Home Manager settings.</summary>
    public static Option<string> StateVersion { get; } = OptionTypes.String("home", "stateVersion");

    /// <summary>Packages installed in the user's environment.</summary>
    public static Option<IReadOnlyList<Package>> Packages { get; } = OptionTypes.Packages("home", "packages");

    /// <summary>Whether to enable Git configuration.</summary>
    public static Option<bool> GitEnabled { get; } = OptionTypes.Bool("programs", "git", "enable");
}
