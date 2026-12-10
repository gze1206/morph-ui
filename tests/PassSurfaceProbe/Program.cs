using System;
using System.Collections.Generic;
using System.Reflection;

if (SurfaceScanner.Find(typeof(ForbiddenRegistration), "RegisterCompilerPass").Count == 0)
    throw new InvalidOperationException("Public compiler pass registration was not detected.");
Console.WriteLine("Public signature canaries passed");

public sealed class ForbiddenRegistration { public void RegisterCompilerPass(object value) { } }
internal static class SurfaceScanner
{
    public static IReadOnlyList<string> Find(Type type, string forbiddenMember) => Array.Empty<string>();
}
