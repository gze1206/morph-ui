using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Morph.Core.Backend;

var forbiddenTypes = new HashSet<string>(StringComparer.Ordinal) { typeof(CanarySemanticDocument).FullName! };
var forbiddenMembers = new HashSet<string>(StringComparer.Ordinal) { "RegisterCompilerPass" };
void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
Require(SurfaceScanner.Find(typeof(ForbiddenRegistration), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("RegisterCompilerPass")), "Public compiler pass registration was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenProperty), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("RegisterCompilerPass")), "Public compiler pass property was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenSignature), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(nameof(CanarySemanticDocument))), "Nested public signature was not detected.");
Require(SurfaceScanner.Find(typeof(SafeSurface), forbiddenTypes, forbiddenMembers).Count == 0, "Private members were incorrectly treated as public.");
var productionTypes = new HashSet<string>(StringComparer.Ordinal) { "Morph.Core.SemanticIr", "Morph.Core.SemanticIr+SemanticDocument", "Morph.Core.SemanticIr+SemanticNode" };
var productionMembers = new HashSet<string>(StringComparer.Ordinal) { "RegisterCompilerPass", "AddCompilerPass", "RegisterCompilePass", "AddCompilePass" };
var found = typeof(IBackend).Assembly.GetExportedTypes().SelectMany(type => SurfaceScanner.Find(type, productionTypes, productionMembers)).ToArray();
Require(found.Length == 0, "Selected forbidden public signatures: " + string.Join(", ", found));
Console.WriteLine("Public signature canaries passed");

public sealed class CanarySemanticDocument { }
public sealed class ForbiddenRegistration { public void RegisterCompilerPass(object value) { } }
public sealed class ForbiddenProperty { public object RegisterCompilerPass { get; set; } = new(); }
public sealed class ForbiddenSignature { public Dictionary<string, CanarySemanticDocument[]> Describe() => new(); }
public sealed class SafeSurface { private CanarySemanticDocument Hidden() => new(); private void RegisterCompilerPass(object value) { } public string Name => "safe"; }

internal static class SurfaceScanner
{
    public static IReadOnlyList<string> Find(Type type, ISet<string> forbiddenTypes, ISet<string> forbiddenMembers)
    {
        var found = new List<string>();
        void CheckType(Type? candidate, string location)
        {
            if (candidate == null) return;
            if (candidate.HasElementType) { CheckType(candidate.GetElementType(), location); return; }
            if (candidate.FullName != null && forbiddenTypes.Contains(candidate.FullName)) found.Add(location + ": " + candidate.FullName);
            if (candidate.IsGenericParameter)
                foreach (var constraint in candidate.GetGenericParameterConstraints()) CheckType(constraint, location);
            else if (candidate.IsGenericType)
                foreach (var argument in candidate.GetGenericArguments()) CheckType(argument, location);
        }
        CheckType(type, type.FullName ?? type.Name);
        CheckType(type.BaseType, type.Name + " base");
        foreach (var iface in type.GetInterfaces()) CheckType(iface, type.Name + " interface");
        foreach (var parameter in type.GetGenericArguments().Where(arg => arg.IsGenericParameter)) CheckType(parameter, type.Name + " constraint");
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        foreach (var field in type.GetFields(flags))
            if (field.IsPublic || field.IsFamily || field.IsFamilyOrAssembly) CheckType(field.FieldType, type.Name + "." + field.Name);
        foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
        {
            if (!method.IsPublic && !method.IsFamily && !method.IsFamilyOrAssembly) continue;
            var location = type.Name + "." + method.Name;
            if (forbiddenMembers.Contains(method.Name)) found.Add(location);
            if (method is MethodInfo info) CheckType(info.ReturnType, location + " return");
            foreach (var parameter in method.GetParameters()) CheckType(parameter.ParameterType, location + " parameter " + parameter.Name);
            foreach (var parameter in method.GetGenericArguments().Where(arg => arg.IsGenericParameter)) CheckType(parameter, location + " constraint");
        }
        return found;
    }
}
