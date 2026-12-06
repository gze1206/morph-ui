open System
open System.IO
open System.Text
open Morph.Core.UI

[<EntryPoint>]
let main args =
    let nested = panel 80. 40. [label 30. 10. "한글 & UI" |> named "label" |> bindText "value {x}"; button 20. 10. "Go" "go" |> position 2.5 4.]
    let root = panel 120. 80. [nested |> clip; icon 12. 12. "coin"]
    let value = document "fixture" 120. 80. root |> json
    let framework = typeof<Morph.Core.Node>.Assembly.GetCustomAttributes(typeof<System.Runtime.Versioning.TargetFrameworkAttribute>, false)[0] :?> System.Runtime.Versioning.TargetFrameworkAttribute
    File.WriteAllText(args[0] + ".tfm", framework.FrameworkName)
    File.WriteAllText(args[0], value, UTF8Encoding(false))
    0
