using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static CODE.Framework.Services.Dsl.ContractParser;

namespace CODE.Framework.Services.Dsl;

internal sealed class DataClassDefaults(HashSet<(string Type, string Member)> inferred, HashSet<(string Type, string Member)> circular,
    HashSet<(string Type, string Member)> enumInitializers) : IEquatable<DataClassDefaults>
{
    private readonly HashSet<(string Type, string Member)> _inferred = inferred;
    private readonly HashSet<(string Type, string Member)> _circular = circular;
    private readonly HashSet<(string Type, string Member)> _enumInitializers = enumInitializers;

    internal bool HasCircularDefaults => _circular.Count > 0;

    internal bool IsCircular(string typeName, string memberName) => _circular.Contains((typeName, memberName));

    internal bool ShouldInitialize(string typeName, string memberName) => _inferred.Contains((typeName, memberName)) && !IsCircular(typeName, memberName);

    internal bool ShouldQualifyEnumInitializer(string typeName, string memberName) => _enumInitializers.Contains((typeName, memberName));

    internal static DataClassDefaults Find(IEnumerable<ContractFile> files, string? rootNamespace, CancellationToken cancellationToken)
    {
        var classes = new Dictionary<string, (TypeScope Scope, DataDefinition Definition)>(StringComparer.Ordinal);
        var enums = new Dictionary<string, EnumDefinition>(StringComparer.Ordinal);
        var typeNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileNamespace = NormalizeNamespace(file.DeclaredNamespace ?? rootNamespace);
            var scope = new TypeScope(fileNamespace, GetImports(file.FileUsings), GetImports(file.NamespaceUsings));
            foreach (var data in file.DataTypes)
            {
                var name = Qualify(fileNamespace, data.Name);
                classes[name] = (scope, data);
                typeNames.Add(name);
            }

            foreach (var definition in file.Enums)
            {
                var name = Qualify(fileNamespace, definition.Name);
                enums[name] = definition;
                typeNames.Add(name);
            }

            if (file.Contract != null) typeNames.Add(Qualify(fileNamespace, file.Contract.Name));
        }

        var constructors = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var inferredMembers = new Dictionary<(string Type, string Member), string>();
        var qualifiedEnums = new HashSet<(string Type, string Member)>();
        foreach (var entry in classes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (scope, definition) = entry.Value;
            var targets = new List<string>();
            var baseType = scope.ResolveType(typeNames, definition.BaseTypeReference);
            if (baseType != null && classes.ContainsKey(baseType)) targets.Add(baseType);

            foreach (var member in definition.Members)
            {
                if (member.IdentifierDefault is { } identifier)
                {
                    var enumName = scope.ResolveType(typeNames, member.TypeReference);
                    if (enumName != null && enums.TryGetValue(enumName, out var enumDefinition) && enumDefinition.HasMember(identifier.Name))
                        qualifiedEnums.Add((entry.Key, member.Name));
                }

                var reference = member.Initializer == null ? member.TypeReference : member.ConstructedType;
                var target = scope.ResolveType(typeNames, reference);
                if (target == null || !classes.ContainsKey(target)) continue;

                targets.Add(target);
                if (member.Initializer == null) inferredMembers[(entry.Key, member.Name)] = target;
            }

            constructors.Add(entry.Key, targets);
        }

        var circularMembers = new HashSet<(string, string)>();
        if (inferredMembers.Count > 0)
        {
            var components = FindConstructorComponents(constructors, cancellationToken);
            foreach (var initializer in inferredMembers)
                if (components[initializer.Value] == components[initializer.Key.Type]) circularMembers.Add(initializer.Key);
        }

        return new DataClassDefaults(new HashSet<(string, string)>(inferredMembers.Keys), circularMembers, qualifiedEnums);
    }

    internal static string NormalizeNamespace(string? name) => string.IsNullOrWhiteSpace(name) ? string.Empty : GetDataTypeReference(SyntaxFactory.ParseName(name!)) ?? name!;

    internal static string Qualify(string namespaceName, string typeName)
    {
        var name = SyntaxFactory.ParseToken(typeName).ValueText;
        return namespaceName.Length == 0 ? name : namespaceName + "." + name;
    }

    private static (string? Alias, string? Target)[] GetImports(IReadOnlyList<UsingDirectiveSyntax> directives) =>
        directives.Where(static directive => directive.StaticKeyword.RawKind == 0)
            .Select(static directive => (directive.Alias?.Name.Identifier.ValueText, GetDataTypeReference(directive.NamespaceOrType))).ToArray();

    private static Dictionary<string, int> FindConstructorComponents(Dictionary<string, List<string>> constructors, CancellationToken cancellationToken)
    {
        var dependents = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var type in constructors.Keys) dependents.Add(type, []);
        foreach (var entry in constructors)
            foreach (var dependency in entry.Value)
                dependents[dependency].Add(entry.Key);

        // Finish dependencies first, then walk the reverse graph to find classes that can reach one another.
        var finished = new Stack<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<(string Type, bool Expanded)>();
        foreach (var type in constructors.Keys)
        {
            pending.Push((type, false));
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (current, expanded) = pending.Pop();
                if (expanded) finished.Push(current);
                else if (visited.Add(current))
                {
                    pending.Push((current, true));
                    foreach (var dependency in constructors[current])
                        pending.Push((dependency, false));
                }
            }
        }

        var components = new Dictionary<string, int>(StringComparer.Ordinal);
        var component = 0;
        var remaining = new Stack<string>();
        foreach (var type in finished)
        {
            if (components.ContainsKey(type)) continue;
            component++;
            remaining.Push(type);
            while (remaining.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var current = remaining.Pop();
                if (components.ContainsKey(current)) continue;
                components.Add(current, component);
                foreach (var dependent in dependents[current])
                    remaining.Push(dependent);
            }
        }

        return components;
    }

    public bool Equals(DataClassDefaults? other) =>
        other != null && _inferred.SetEquals(other._inferred) && _circular.SetEquals(other._circular) && _enumInitializers.SetEquals(other._enumInitializers);

    public override bool Equals(object? obj) => obj is DataClassDefaults other && Equals(other);

    public override int GetHashCode() => unchecked((_inferred.Count * 397 ^ _circular.Count) * 397 ^ _enumInitializers.Count);

    private sealed class TypeScope(string namespaceName, (string? Alias, string? Target)[] fileImports, (string? Alias, string? Target)[] namespaceImports)
    {
        private const string GlobalPrefix = "global::";
        private static readonly char[] NameSeparators = ['.', ':'];

        internal string? ResolveType(HashSet<string> types, string? reference)
        {
            if (reference == null) return null;
            if (reference.StartsWith(GlobalPrefix, StringComparison.Ordinal)) return FindQualified(types, string.Empty, reference);
            if (TryResolveAlias(types, namespaceImports, namespaceName, reference, out var scopedAlias)) return scopedAlias;

            var localName = Join(namespaceName, reference);
            if (types.Contains(localName)) return localName;
            var scopedImport = FindImportedType(types, namespaceImports, namespaceName, reference);
            if (scopedImport != null) return scopedImport;
            if (TryResolveAlias(types, fileImports, string.Empty, reference, out var fileAlias)) return fileAlias;

            if (reference.IndexOf('.') >= 0 && types.Contains(reference)) return reference;
            return FindImportedType(types, fileImports, string.Empty, reference);
        }

        private static bool TryResolveAlias(HashSet<string> types, (string? Alias, string? Target)[] imports, string scope, string reference, out string? fullName)
        {
            fullName = null;
            if (imports.Length == 0) return false;
            var separator = reference.IndexOfAny(NameSeparators);
            var alias = separator < 0 ? reference : reference.Substring(0, separator);
            foreach (var import in imports)
            {
                if (import.Alias != alias) continue;
                if (import.Target == null) return true;
                var remaining = separator < 0 ? string.Empty : "." + reference.Substring(separator + (reference[separator] == ':' ? 2 : 1));
                fullName = FindQualified(types, scope, import.Target + remaining);
                return true;
            }

            return false;
        }

        private static string? FindImportedType(HashSet<string> types, (string? Alias, string? Target)[] imports, string scope, string reference)
        {
            if (imports.Length == 0 || reference.IndexOfAny(NameSeparators) >= 0) return null;

            string? resolved = null;
            foreach (var (alias, target) in imports)
            {
                if (alias != null || target == null) continue;
                var candidate = FindQualified(types, scope, target + "." + reference);
                if (candidate == null) continue;
                if (resolved != null && resolved != candidate) return null;
                resolved = candidate;
            }

            return resolved;
        }

        private static string? FindQualified(HashSet<string> types, string scope, string reference)
        {
            if (reference.StartsWith(GlobalPrefix, StringComparison.Ordinal))
            {
                var fullName = reference.Substring(GlobalPrefix.Length);
                return types.Contains(fullName) ? fullName : null;
            }

            var localName = Join(scope, reference);
            if (types.Contains(localName)) return localName;
            return types.Contains(reference) ? reference : null;
        }

        private static string Join(string scope, string reference) => scope.Length == 0 ? reference : scope + "." + reference;
    }
}
