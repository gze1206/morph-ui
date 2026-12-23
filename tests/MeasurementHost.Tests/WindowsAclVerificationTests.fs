module MeasurementHost.WindowsAclVerificationTests

open System
open Xunit
open MeasurementHost.WindowsAclVerification

// GH-164 AC-9: only explicitly listed directory grants and inheritance are accepted.
[<Fact>]
let ``explicit grant is accepted and unexpected entries are refused`` () =
    let grant = { Grant.Sid = "S-1-5-18"; Mask = 1u; Flags = 0uy }
    let policy = { Grants = [grant]; AllowInherited = false; RequireProtected = true }
    let ace = { Ace.Sid = grant.Sid; Mask = grant.Mask; Flags = grant.Flags; Kind = 0uy }
    let snapshot = { Present = true; Protected = true; Aces = [ace] }
    Assert.True(evaluate policy snapshot)
    Assert.False(evaluate policy { snapshot with Present = false })
    Assert.False(evaluate policy { snapshot with Protected = false })
    Assert.False(evaluate policy { snapshot with Aces = [ { ace with Mask = 3u } ] })
    Assert.False(evaluate policy { snapshot with Aces = [ { ace with Sid = "S-1-1-0" } ] })
    Assert.False(evaluate policy { snapshot with Aces = [ { ace with Kind = 1uy } ] })
    Assert.False(evaluate policy { snapshot with Aces = [ { ace with Flags = 16uy } ] })

[<Fact>]
let ``invalid handle and non Windows fail closed`` () =
    let policy = { Grants = []; AllowInherited = false; RequireProtected = true }
    Assert.False(verify null policy)

// GH-164 AC-9: unsupported types, malformed policies and failures are not evidence.
[<Fact>]
let ``malformed ACL and injected failures are rejected`` () =
    let grant = { Grant.Sid = "S-1-5-18"; Mask = 3u; Flags = 0uy }
    let policy = { Grants = [grant]; AllowInherited = false; RequireProtected = true }
    let ace = { Ace.Sid = grant.Sid; Mask = 1u; Flags = 0uy; Kind = 0uy }
    let good = { Present = true; Protected = true; Aces = [ace] }
    Assert.True(evaluate policy good)
    for malformed in [ { good with Aces = [] }; { good with Aces = [ace; ace] }; { good with Aces = [{ace with Kind = 5uy}] }; { good with Aces = [{ace with Flags = 128uy}] }; { good with Aces = [{ace with Mask = 0u}] }; { good with Aces = [{ace with Mask = 0x80000000u}] } ] do
        Assert.False(evaluate policy malformed)
    for malformed in [ {policy with Grants = []}; {policy with Grants = [grant; grant]}; {policy with Grants = [{grant with Sid = "invalid"}]}; {policy with Grants = [{grant with Mask = 0x10000000u}]} ] do
        Assert.False(evaluate malformed good)
    Assert.False(check (fun () -> false) (fun () -> failwith "must not read") policy)
    Assert.False(check (fun () -> failwith "directory failure") (fun () -> Some good) policy)
    Assert.False(check (fun () -> true) (fun () -> None) policy)
    Assert.False(check (fun () -> true) (fun () -> failwith "read failure") policy)
    let inherited = {ace with Flags = 16uy}
    Assert.False(evaluate policy {good with Aces = [inherited]})
    Assert.True(evaluate {policy with AllowInherited = true; Grants = [{grant with Flags = 16uy}]} {good with Aces = [inherited]})

[<System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)>]
extern Microsoft.Win32.SafeHandles.SafeFileHandle private CreateFileW(string path, uint32 access, uint32 share, nativeint security, uint32 creation, uint32 flags, nativeint templateHandle)

// GH-164 AC-9: a real Windows handle is inspected and a mismatching policy is rejected.
[<Fact>]
let ``Windows reads a protected directory DACL through its handle`` () =
    if OperatingSystem.IsWindows() then
        let path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        let dir = System.IO.Directory.CreateDirectory(path)
        try
            let sid = System.Security.Principal.WindowsIdentity.GetCurrent().User
            let security = System.Security.AccessControl.DirectorySecurity()
            security.SetAccessRuleProtection(true, false)
            security.AddAccessRule(System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.InheritanceFlags.ContainerInherit ||| System.Security.AccessControl.InheritanceFlags.ObjectInherit, System.Security.AccessControl.PropagationFlags.None, System.Security.AccessControl.AccessControlType.Allow))
            System.IO.FileSystemAclExtensions.SetAccessControl(dir, security)
            use handle = CreateFileW(path, 0x20080u, 7u, 0n, 3u, 0x02200000u, 0n)
            Assert.False(handle.IsInvalid)
            let grant = { Grant.Sid = sid.Value; Mask = 0x001F01FFu; Flags = 3uy }
            let policy = { Grants = [grant]; AllowInherited = false; RequireProtected = true }
            Assert.True(verify handle policy)
            Assert.False(verify handle {policy with Grants = [{grant with Mask = 1u}]})
            handle.Dispose()
            Assert.False(verify handle policy)
        finally System.IO.Directory.Delete(path, true)


// GH-164 AC-9: valid non-Windows handles must never be accepted.
[<Fact>]
let ``non Windows refuses an open handle`` () =
    if not (OperatingSystem.IsWindows()) then
        use stream = System.IO.File.OpenRead(System.IO.Path.GetTempFileName())
        try
            let policy = { Grants = [{ Sid = "S-1-5-18"; Mask = 1u; Flags = 0uy }]; AllowInherited = false; RequireProtected = true }
            Assert.False(verify stream.SafeFileHandle policy)
        finally System.IO.File.Delete(stream.Name)

// GH-164 AC-9: the native query rejects a real deny and a real unlisted grant.
[<Fact>]
let ``Windows rejects actual deny and unlisted ACEs`` () =
    if OperatingSystem.IsWindows() then
        let path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"))
        let dir = System.IO.Directory.CreateDirectory(path)
        try
            let sid = System.Security.Principal.WindowsIdentity.GetCurrent().User
            let everyone = System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.WorldSid, null)
            let rights = System.Security.AccessControl.FileSystemRights.FullControl
            let allow (principal: System.Security.Principal.IdentityReference) (r: System.Security.AccessControl.FileSystemRights) = System.Security.AccessControl.FileSystemAccessRule(principal, r, System.Security.AccessControl.AccessControlType.Allow)
            let mkSecurity () =
                let security = System.Security.AccessControl.DirectorySecurity()
                security.SetAccessRuleProtection(true, false)
                security.AddAccessRule(allow sid rights)
                security
            let grant = { Grant.Sid = sid.Value; Mask = 0x001F01FFu; Flags = 0uy }
            let policy = { Grants = [grant]; AllowInherited = false; RequireProtected = true }
            let inspect security =
                System.IO.FileSystemAclExtensions.SetAccessControl(dir, security)
                use handle = CreateFileW(path, 0x20080u, 7u, 0n, 3u, 0x02200000u, 0n)
                Assert.False(handle.IsInvalid)
                verify handle policy
            Assert.True(inspect (mkSecurity()))
            let unexpected = mkSecurity()
            unexpected.AddAccessRule(allow everyone System.Security.AccessControl.FileSystemRights.ReadData)
            Assert.False(inspect unexpected)
            let denied = mkSecurity()
            denied.AddAccessRule(System.Security.AccessControl.FileSystemAccessRule(sid, System.Security.AccessControl.FileSystemRights.WriteData, System.Security.AccessControl.AccessControlType.Deny))
            Assert.False(inspect denied)
        finally System.IO.Directory.Delete(path, true)

