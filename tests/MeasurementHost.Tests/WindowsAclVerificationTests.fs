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
