using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using System.Runtime.Versioning;
using Morph.Core.Backend;

var forbiddenTypes = new HashSet<string>(StringComparer.Ordinal) { typeof(CanarySemanticDocument).FullName!, "ICompilerPass", "ICompilePass" };
var forbiddenMembers = new HashSet<string>(StringComparer.Ordinal) { "RegisterCompilerPass" };
void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
Require(SurfaceScanner.Find(typeof(ForbiddenRegistration), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("RegisterCompilerPass")), "Public compiler pass registration was not detected.");
Require(SurfaceScanner.Find(typeof(ICompilerPass), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("ICompilerPass")), "Public compiler pass type was not detected.");
Require(SurfaceScanner.Find(typeof(ICompilePass<>), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("ICompilePass")), "Generic compiler pass type was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenProperty), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("RegisterCompilerPass")), "Public compiler pass property was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenSignature), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(nameof(CanarySemanticDocument))), "Nested public signature was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenField), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(nameof(CanarySemanticDocument))), "Public field signature was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenArgument), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("parameter")), "Method parameter was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenConstructor), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("parameter")), "Constructor parameter was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenBase), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(" base")), "Base type was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenInterface), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(" interface")), "Interface was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenMethodConstraint), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(" constraint")), "Method constraint was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenProtected), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("ProtectedLeak")), "Protected member was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenProtectedInternal), forbiddenTypes, forbiddenMembers).Any(x => x.Contains("ProtectedInternalLeak")), "Protected internal member was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenEvent), forbiddenTypes, forbiddenMembers).Any(x => x.EndsWith(".RegisterCompilerPass")), "Public event name was not detected.");
Require(SurfaceScanner.Find(typeof(ForbiddenConstraint<>), forbiddenTypes, forbiddenMembers).Any(x => x.Contains(nameof(CanarySemanticDocument))), "Generic constraint was not detected.");
Require(SurfaceScanner.Find(typeof(RecursiveConstraint<>), forbiddenTypes, forbiddenMembers).Count == 0, "Recursive generic constraint was misclassified.");
Require(SurfaceScanner.Find(typeof(SafeSurface), forbiddenTypes, forbiddenMembers).Count == 0, "Private members were incorrectly treated as public.");
var productionMembers = new HashSet<string>(StringComparer.Ordinal) { "RegisterCompilerPass", "AddCompilerPass", "RegisterCompilePass", "AddCompilePass" };
void CheckAssembly(Assembly assembly, string expectedFramework)
{
    var framework = assembly.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName;
    Require(framework == expectedFramework, $"Expected {expectedFramework}, found {framework ?? "none"}.");
    var semantic = assembly.GetType("Morph.Core.SemanticIr", throwOnError: true)!;
    assembly.GetType("Morph.Core.SemanticIr+SemanticDocument", throwOnError: true);
    assembly.GetType("Morph.Core.SemanticIr+SemanticNode", throwOnError: true);
    var productionTypes = new HashSet<string>(StringComparer.Ordinal) { semantic.FullName!, "ICompilerPass", "ICompilePass", "ICompilerPassPlugin" };
    void AddNested(Type parent) {
        foreach (var nested in parent.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) {
            if (nested.FullName != null) productionTypes.Add(nested.FullName);
            AddNested(nested);
        }
    }
    AddNested(semantic);
    var found = assembly.GetExportedTypes().SelectMany(type => SurfaceScanner.Find(type, productionTypes, productionMembers)).ToArray();
    Require(found.Length == 0, "Selected forbidden public signatures: " + string.Join(", ", found));
    Console.WriteLine($"Checked {framework}: IR anchors and selected public signatures");
}
CheckAssembly(typeof(IBackend).Assembly, ".NETCoreApp,Version=v11.0");
Require(args.Length == 1 && System.IO.Path.IsPathFullyQualified(args[0]), "Absolute netstandard assembly path is required.");
var context = new AssemblyLoadContext("netstandard-check", isCollectible: true);
context.Resolving += (_, name) => AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(assembly => assembly.GetName().Name == name.Name);
var standard = context.LoadFromAssemblyPath(args[0]);
CheckAssembly(standard, ".NETStandard,Version=v2.1");
context.Unload();
Console.WriteLine("Public signature canaries passed");

public class CanarySemanticDocument { }
public interface ICompilerPass { }
public interface ICompilePass<T> { }
public sealed class ForbiddenRegistration { public void RegisterCompilerPass(object value) { } }
public sealed class ForbiddenProperty { public object RegisterCompilerPass { get; set; } = new(); }
public sealed class ForbiddenSignature { public Dictionary<string, CanarySemanticDocument[]> Describe() => new(); }
public sealed class ForbiddenField { public CanarySemanticDocument[] Value = Array.Empty<CanarySemanticDocument>(); }
public sealed class ForbiddenArgument { public void Accept(ref CanarySemanticDocument value) { } }
public sealed class ForbiddenConstructor { public ForbiddenConstructor(CanarySemanticDocument value) { } }
public sealed class ForbiddenBase : List<CanarySemanticDocument> { }
public interface ForbiddenInterface : IEnumerable<CanarySemanticDocument> { }
public sealed class ForbiddenMethodConstraint { public void Check<T>() where T : CanarySemanticDocument { } }
public class ForbiddenProtected { protected CanarySemanticDocument ProtectedLeak() => new(); }
public class ForbiddenProtectedInternal { protected internal CanarySemanticDocument ProtectedInternalLeak() => new(); }
public sealed class ForbiddenEvent { public event EventHandler? RegisterCompilerPass { add { } remove { } } }
public sealed class ForbiddenConstraint<T> where T : CanarySemanticDocument { }
public sealed class RecursiveConstraint<T> where T : IComparable<T> { }
public sealed class SafeSurface { private CanarySemanticDocument Hidden() => new(); private void RegisterCompilerPass(object value) { } public string Name => "safe"; }

internal static class SurfaceScanner
{
    public static IReadOnlyList<string> Find(Type type, ISet<string> forbiddenTypes, ISet<string> forbiddenMembers)
    {
        var found = new List<string>();
        // Test-only fault injection verifies that each canary fails when its path is omitted.
        var skip = Environment.GetEnvironmentVariable("MORPH_TEST_SKIP_SIGNATURE");
        var visiting = new HashSet<Type>();
        void CheckType(Type? candidate, string location)
        {
            if (candidate == null || !visiting.Add(candidate)) return;
            try {
                if (candidate.HasElementType) { CheckType(candidate.GetElementType(), location); return; }
                var identity = candidate.IsGenericType ? candidate.GetGenericTypeDefinition().FullName : candidate.FullName;
                var name = candidate.Name.Split('`')[0];
                if ((identity != null && forbiddenTypes.Contains(identity)) || forbiddenTypes.Contains(name)) found.Add(location + ": " + (identity ?? name));
                if (candidate.IsGenericParameter)
                    foreach (var constraint in candidate.GetGenericParameterConstraints()) CheckType(constraint, location);
                else if (candidate.IsGenericType)
                    foreach (var argument in candidate.GetGenericArguments()) CheckType(argument, location);
            } finally { visiting.Remove(candidate); }
        }
        CheckType(type, type.FullName ?? type.Name);
        if (skip != "base") CheckType(type.BaseType, type.Name + " base");
        if (skip != "interface") foreach (var iface in type.GetInterfaces()) CheckType(iface, type.Name + " interface");
        foreach (var parameter in type.GetGenericArguments().Where(arg => arg.IsGenericParameter)) CheckType(parameter, type.Name + " constraint");
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
        bool Visible(MethodBase? member) => member != null && (member.IsPublic || (skip != "protected" && member.IsFamily) || (skip != "protected-internal" && member.IsFamilyOrAssembly));
        foreach (var field in type.GetFields(flags))
            if (field.IsPublic || (skip != "protected" && field.IsFamily) || (skip != "protected-internal" && field.IsFamilyOrAssembly)) {
                if (forbiddenMembers.Contains(field.Name)) found.Add(type.Name + "." + field.Name);
                CheckType(field.FieldType, type.Name + "." + field.Name);
            }
        foreach (var property in type.GetProperties(flags))
            if (property.GetAccessors(true).Any(Visible) && forbiddenMembers.Contains(property.Name)) found.Add(type.Name + "." + property.Name);
        if (skip != "event") foreach (var item in type.GetEvents(flags))
            if ((Visible(item.GetAddMethod(true)) || Visible(item.GetRemoveMethod(true))) && forbiddenMembers.Contains(item.Name)) found.Add(type.Name + "." + item.Name);
        foreach (var method in type.GetMethods(flags).Cast<MethodBase>().Concat(type.GetConstructors(flags)))
        {
            if (!Visible(method)) continue;
            var location = type.Name + "." + method.Name;
            if (forbiddenMembers.Contains(method.Name)) found.Add(location);
            if (method is MethodInfo info) CheckType(info.ReturnType, location + " return");
            if (!(method is ConstructorInfo && skip == "constructor-parameter") && !(method is MethodInfo && skip == "method-parameter"))
                foreach (var parameter in method.GetParameters()) CheckType(parameter.ParameterType, location + " parameter " + parameter.Name);
            if (skip != "method-constraint") foreach (var parameter in method.GetGenericArguments().Where(arg => arg.IsGenericParameter)) CheckType(parameter, location + " constraint");
        }
        return found;
    }
}
