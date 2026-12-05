namespace Morph.Core

module LayoutCombinators =
    let position x y node = { node with layout = { node.layout with x = x; y = y } }

    let row gap children =
        children |> List.mapFold (fun x n -> position x 0. n, x + n.layout.width + gap) 0. |> fst

    let column gap children =
        children |> List.mapFold (fun y n -> position 0. y n, y + n.layout.height + gap) 0. |> fst

    let padding amount children =
        children |> List.map (fun n -> position (n.layout.x + amount) (n.layout.y + amount) n)

    let wrap width gapX gapY children =
        let place (x, y, lineHeight) n =
            let x, y, lineHeight =
                if x > 0. && x + n.layout.width > width then 0., y + lineHeight + gapY, 0.
                else x, y, lineHeight
            position x y n, (x + n.layout.width + gapX, y, max lineHeight n.layout.height)
        children |> List.mapFold place (0., 0., 0.) |> fst
