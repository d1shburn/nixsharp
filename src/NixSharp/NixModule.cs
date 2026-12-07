namespace NixSharp;

/// <summary>Symbolic module arguments resolved by Nix when a configuration is evaluated.</summary>
public static class NixScope
{
    public static NixExpr Config { get; } = Nix.Var("config");
    public static NixExpr Pkgs { get; } = Nix.Var("pkgs");
    public static NixExpr Lib { get; } = Nix.Var("lib");
    public static NixExpr Inputs { get; } = Nix.Var("inputs");

    public static NixExpr Input(string name, params string[] path) => Inputs.Select([name, .. path]);
}

/// <summary>Build a native module containing imports, option declarations, and deferred configuration.</summary>
public sealed class NixModule
{
    private readonly List<NixExpr> imports = [];
    private readonly List<NixBinding> definitions = [];
    private readonly Dictionary<string, NixBinding> assignments = new(StringComparer.Ordinal);
    private readonly List<NixExpr> fragments = [];
    private readonly SortedSet<string> arguments = new(StringComparer.Ordinal)
        { "config", "inputs", "lib", "pkgs" };
    private NixExpr? declaredOptions;

    /// <summary>Declare a module argument and reference it at evaluation time.</summary>
    public NixExpr Argument(string name)
    {
        var reference = Nix.Var(name);
        arguments.Add(name);
        return reference;
    }

    /// <summary>Provide a lazy argument through <c>_module.args</c> after imports are resolved.</summary>
    public NixModule ProvideArgument(string name, NixExpr value)
    {
        _ = Nix.Var(name);
        return SetNative(["_module", "args", name], value);
    }

    public NixModule Set<T>(Option<T> option, T value) => Set(option, option.Value(value));

    public NixModule Set<T>(Option<T> option, NixValue<T> value) => SetNative(option.Path, value.Expression);

    public NixModule SetDefault<T>(Option<T> option, T value) => Set(option, option.Value(value).Default());

    public NixModule SetForce<T>(Option<T> option, T value) => Set(option, option.Value(value).Force());

    public NixModule SetOverride<T>(Option<T> option, long priority, T value) =>
        Set(option, option.Value(value).Override(priority));

    public NixModule SetExpression<T>(Option<T> option, NixExpr expression) => Set(option, option.Expression(expression));

    /// <summary>Assign a property value. Reassigning the same property replaces its previous value in this module.</summary>
    public void Assign<T>(Option<T> option, T value) => Assign(option, option.Value(value));

    /// <summary>Assign a property value with a deferred expression or a Nix priority.</summary>
    public void Assign<T>(Option<T> option, NixValue<T> value)
    {
        var binding = new NixBinding(option.Path, value.Expression);
        assignments[string.Join('\0', binding.Path)] = binding;
    }

    public NixModule SetNative(IEnumerable<string> path, NixExpr value)
    {
        definitions.Add(new NixBinding(path, value));
        return this;
    }

    public NixModule Import(string relativePath) => Import(Nix.Path(relativePath));

    /// <summary>Import a snapshot of another C# module as a separate Nix module.</summary>
    public NixModule Import(NixModule module) => Import(module.Expression());

    public NixModule Import(NixExpr module)
    {
        ArgumentNullException.ThrowIfNull(module);
        imports.Add(module);
        return this;
    }

    /// <summary>Add a configuration fragment, such as a deferred <c>mkIf</c>.</summary>
    public NixModule Configure(NixExpr fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        fragments.Add(fragment);
        return this;
    }

    /// <summary>Guard module definitions with a condition evaluated by Nix.</summary>
    public NixModule ConfigureWhen(NixValue<bool> condition, NixExpr fragment) =>
        Configure(MkIf(condition.Expression, fragment));

    /// <summary>Supply the native module's <c>options</c> attribute set.</summary>
    public NixModule DeclareOptions(NixExpr options)
    {
        declaredOptions = options ?? throw new ArgumentNullException(nameof(options));
        return this;
    }

    /// <summary>Add a native overlay of the form <c>final: prev: { ... }</c>.</summary>
    public NixModule Overlay(NixExpr overlay) =>
        Configure(Nix.Attrs(new NixBinding(["nixpkgs", "overlays"], Nix.List(overlay))));

    /// <summary>Attach a Home Manager user module. The calling system must import Home Manager.</summary>
    public NixModule HomeUser(string user, NixModule module) =>
        SetNative(["home-manager", "users", user], module.Expression());

    /// <summary>Emit a module with NixOS arguments. Flakes supply <c>inputs</c> through specialArgs.</summary>
    public NixExpr Expression()
    {
        var config = Nix.Attrs(definitions.Concat(assignments.Values));
        var bindings = new List<NixBinding>();
        if (imports.Count > 0)
        {
            bindings.Add(Nix.Bind("imports", Nix.List(imports)));
        }

        if (declaredOptions is not null)
        {
            bindings.Add(Nix.Bind("options", declaredOptions));
        }

        bindings.Add(Nix.Bind("config", fragments.Count == 0 ? config : MkMerge(fragments.Prepend(config))));
        return Nix.Lambda(arguments, Nix.Attrs(bindings), variadic: true);
    }

    public static NixExpr MkIf(NixExpr condition, NixExpr fragment) =>
        Nix.Apply(Nix.Apply(Nix.Select(NixScope.Lib, "mkIf"), condition), fragment);

    public static NixExpr MkMerge(params IEnumerable<NixExpr> fragments) =>
        Nix.Apply(Nix.Select(NixScope.Lib, "mkMerge"), Nix.List(fragments));

    public static NixExpr MkDefault(NixExpr value) => Nix.Apply(Nix.Select(NixScope.Lib, "mkDefault"), value);
    public static NixExpr MkForce(NixExpr value) => Nix.Apply(Nix.Select(NixScope.Lib, "mkForce"), value);

    public static NixExpr MkOverride(long priority, NixExpr value) =>
        Nix.Apply(Nix.Apply(Nix.Select(NixScope.Lib, "mkOverride"), Nix.Int(priority)), value);
}
