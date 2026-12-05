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

    // Measurement is bottom-up; allocation and placement are top-down.
    let resolve viewportWidth viewportHeight root =
        let finiteNonnegative name value =
            if not (System.Double.IsFinite value) || value < 0. then invalidArg name "must be finite and nonnegative"
            value
        let dimension mode intrinsic =
            match mode with
            | Fixed n -> finiteNonnegative "size" n
            | Hug -> intrinsic
            | Fill weight -> finiteNonnegative "weight" weight |> ignore; 0.
            | Percent ratio -> finiteNonnegative "ratio" ratio |> ignore; 0.
        let rec measure (node: Node) =
            let children = List.map measure node.children
            let p = finiteNonnegative "padding" node.spec.padding
            let gap n count = finiteNonnegative "gap" n * float (max 0 (count - 1))
            let w, h =
                match node.spec.flow with
                | Row g -> (children |> List.sumBy (fun n -> n.layout.width)) + gap g children.Length, (children |> List.fold (fun v n -> max v n.layout.height) 0.)
                | Column g -> (children |> List.fold (fun v n -> max v n.layout.width) 0.), (children |> List.sumBy (fun n -> n.layout.height)) + gap g children.Length
                | Absolute -> (children |> List.fold (fun v n -> max v (n.layout.x + n.layout.width)) 0.), (children |> List.fold (fun v n -> max v (n.layout.y + n.layout.height)) 0.)
            let textWidth, textHeight =
                if node.kind = "label" && not (isNull node.text) then
                    let font = if node.style.fontSize.HasValue then node.style.fontSize.Value else 16.
                    float node.text.Length * font * 0.6, font * 1.2
                else 0., 0.
            { node with children = children; layout = { node.layout with width = dimension node.spec.width (max textWidth (w + 2. * p)); height = dimension node.spec.height (max textHeight (h + 2. * p)) } }
        let rec arrange availableWidth availableHeight (node: Node) =
            let choose mode measured available =
                match mode with Fixed _ | Hug -> measured | Fill _ -> available | Percent r -> available * r
            let w = choose node.spec.width node.layout.width availableWidth
            let h = choose node.spec.height node.layout.height availableHeight
            let p = node.spec.padding
            let innerW, innerH = max 0. (w - 2. * p), max 0. (h - 2. * p)
            let flow = node.spec.flow
            let horizontal = match flow with Row _ -> true | _ -> false
            let isStack = match flow with Absolute -> false | _ -> true
            let gap = match flow with Row g | Column g -> g | Absolute -> 0.
            let main = if horizontal then innerW else innerH
            let mode (n: Node) = if horizontal then n.spec.width else n.spec.height
            let measured (n: Node) = if horizontal then n.layout.width else n.layout.height
            let weight = node.children |> List.sumBy (fun n -> match mode n with Fill x -> x | _ -> 0.)
            let used = node.children |> List.sumBy (fun n -> match mode n with Fill _ -> 0. | Percent r -> main * r | _ -> measured n)
            let remaining = max 0. (main - used - gap * float (max 0 (node.children.Length - 1)))
            let mutable cursor = p
            let children = node.children |> List.map (fun n ->
                let allocation = match mode n with Fill x when weight > 0. -> remaining * x / weight | _ -> main
                let aw, ah =
                    if isStack then (if horizontal then allocation, innerH else innerW, allocation)
                    elif not (isNull (box node.grid)) then node.grid.cellWidth, node.grid.cellHeight
                    else innerW, innerH
                let child = arrange aw ah n
                let x, y = if not isStack then p + n.layout.x, p + n.layout.y elif horizontal then cursor, p else p, cursor
                if isStack then cursor <- cursor + (if horizontal then child.layout.width else child.layout.height) + gap
                { child with layout = { child.layout with x = x; y = y } })
            { node with layout = { node.layout with width = w; height = h }; children = children }
        root |> measure |> arrange viewportWidth viewportHeight
