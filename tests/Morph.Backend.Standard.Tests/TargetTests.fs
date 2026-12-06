module Morph.Backend.Standard.TargetTests

open System.Runtime.Versioning
open Xunit

[<Fact>]
let ``GH-46 AC-5 standard service tests load the netstandard assembly`` () =
    let attribute = typeof<Morph.Core.Node>.Assembly.GetCustomAttributes(typeof<TargetFrameworkAttribute>, false)[0] :?> TargetFrameworkAttribute
    Assert.Equal(".NETStandard,Version=v2.1", attribute.FrameworkName)
