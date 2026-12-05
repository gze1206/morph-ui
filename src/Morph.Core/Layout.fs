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
        let edges (node: Node) =
            let p =
                match node.spec.paddingEdges with
                | Some e -> e
                | None -> let v = node.spec.padding in { top = v; right = v; bottom = v; left = v }
            if node.kind = "panel" && not (isNull node.style.imageSlice) && node.style.imageSlice.Length = 4 then
                let s = node.style.imageSlice
                { top = max p.top s[1]; right = max p.right s[2]; bottom = max p.bottom s[3]; left = max p.left s[0] }
            else p
        let clamp low high value =
            if not (System.Double.IsFinite low) || low < 0. || System.Double.IsNaN high || high < low then invalidArg "constraints" "invalid minimum or maximum"
            min high (max low value)
        let rec measure (node: Node) =
            let children = List.map measure node.children
            let p = edges node
            for v in [p.top; p.right; p.bottom; p.left] do finiteNonnegative "padding" v |> ignore
            for v in [node.spec.margin.top; node.spec.margin.right; node.spec.margin.bottom; node.spec.margin.left] do
                if not (System.Double.IsFinite v) then invalidArg "margin" "must be finite"
            let gap n count = finiteNonnegative "gap" n * float (max 0 (count - 1))
            let w, h =
                match node.spec.flow with
                | Row g -> (children |> List.sumBy (fun n -> n.layout.width + n.spec.margin.left + n.spec.margin.right)) + gap g children.Length, (children |> List.fold (fun v n -> max v (n.layout.height + n.spec.margin.top + n.spec.margin.bottom)) 0.)
                | Column g -> (children |> List.fold (fun v n -> max v (n.layout.width + n.spec.margin.left + n.spec.margin.right)) 0.), (children |> List.sumBy (fun n -> n.layout.height + n.spec.margin.top + n.spec.margin.bottom)) + gap g children.Length
                | Absolute -> (children |> List.fold (fun v n -> max v (n.layout.x + n.spec.margin.left + n.layout.width + n.spec.margin.right)) 0.), (children |> List.fold (fun v n -> max v (n.layout.y + n.spec.margin.top + n.layout.height + n.spec.margin.bottom)) 0.)
            let textWidth, textHeight =
                if node.kind = "label" && not (isNull node.text) then
                    let font = if node.style.fontSize.HasValue then node.style.fontSize.Value else 16.
                    let limit = max 0. (node.spec.maxWidth - p.left - p.right)
                    let mutable lineWidth, widest, lines = 0., 0., 1
                    for c in node.text do
                        if c = '\n' then
                            widest <- max widest lineWidth
                            lineWidth <- 0.
                            lines <- lines + 1
                        elif c <> '\r' then
                            let code = int c
                            let fullWidth = (code >= 0x1100 && code <= 0x11ff) || (code >= 0x2e80 && code <= 0x9fff) || (code >= 0xac00 && code <= 0xd7af) || (code >= 0xff01 && code <= 0xff60)
                            let advance = font * (if fullWidth then 1. else 0.6)
                            if lineWidth > 0. && lineWidth + advance > limit then
                                widest <- max widest lineWidth
                                lineWidth <- 0.
                                lines <- lines + 1
                            lineWidth <- lineWidth + advance
                    max widest lineWidth + p.left + p.right, float lines * font * 1.2 + p.top + p.bottom
                else 0., 0.
            { node with children = children; layout = { node.layout with width = clamp node.spec.minWidth node.spec.maxWidth (dimension node.spec.width (max textWidth (w + p.left + p.right))); height = clamp node.spec.minHeight node.spec.maxHeight (dimension node.spec.height (max textHeight (h + p.top + p.bottom))) } }
        let rec arrange availableWidth availableHeight forceWidth forceHeight (node: Node) =
            let choose mode measured available =
                match mode with Fixed _ | Hug -> measured | Fill _ -> available | Percent r -> available * r
            let w = clamp node.spec.minWidth node.spec.maxWidth (defaultArg forceWidth (choose node.spec.width node.layout.width availableWidth))
            let h = clamp node.spec.minHeight node.spec.maxHeight (defaultArg forceHeight (choose node.spec.height node.layout.height availableHeight))
            let p = edges node
            let innerW, innerH = max 0. (w - p.left - p.right), max 0. (h - p.top - p.bottom)
            let flow = node.spec.flow
            let horizontal = match flow with Row _ -> true | _ -> false
            let isStack = match flow with Absolute -> false | _ -> true
            let gap = match flow with Row g | Column g -> g | Absolute -> 0.
            let main = if horizontal then innerW else innerH
            let mode (n: Node) = if horizontal then n.spec.width else n.spec.height
            let measured (n: Node) = if horizontal then n.layout.width else n.layout.height
            let weight = node.children |> List.sumBy (fun n -> match mode n with Fill x -> x | _ -> 0.)
            let used = node.children |> List.sumBy (fun n -> (if horizontal then n.spec.margin.left + n.spec.margin.right else n.spec.margin.top + n.spec.margin.bottom) + (match mode n with Fill _ -> 0. | Percent r -> main * r | _ -> measured n))
            let remaining = max 0. (main - used - gap * float (max 0 (node.children.Length - 1)))
            let allocated = node.children |> List.map (fun n ->
                let allocation = match mode n with Fill x when weight > 0. -> remaining * x / weight | _ -> main
                let aw, ah =
                    if isStack then (if horizontal then allocation, max 0. (innerH - n.spec.margin.top - n.spec.margin.bottom) else max 0. (innerW - n.spec.margin.left - n.spec.margin.right), allocation)
                    elif not (isNull (box node.grid)) then node.grid.cellWidth, node.grid.cellHeight
                    else innerW, innerH
                let stretch = isStack && node.spec.align = Stretch
                arrange aw ah (if stretch && not horizontal then Some aw else None) (if stretch && horizontal then Some ah else None) n)
            let occupied = allocated |> List.sumBy (fun n -> if horizontal then n.layout.width + n.spec.margin.left + n.spec.margin.right else n.layout.height + n.spec.margin.top + n.spec.margin.bottom)
            let spare = max 0. (main - occupied - gap * float (max 0 (allocated.Length - 1)))
            let offset = match node.spec.justify with Center -> spare / 2. | End -> spare | _ -> 0.
            let spacing = if node.spec.justify = SpaceBetween && allocated.Length > 1 then gap + spare / float (allocated.Length - 1) else gap
            let mutable cursor = (if horizontal then p.left else p.top) + offset
            let children = allocated |> List.map (fun child ->
                let m = child.spec.margin
                let crossSize, crossAvailable, before, after = if horizontal then child.layout.height, innerH, m.top, m.bottom else child.layout.width, innerW, m.left, m.right
                let crossSpare = max 0. (crossAvailable - before - after - crossSize)
                let crossOffset = match node.spec.align with CrossCenter -> crossSpare / 2. | CrossEnd -> crossSpare | _ -> 0.
                let x, y = if not isStack then p.left + child.layout.x + m.left, p.top + child.layout.y + m.top elif horizontal then cursor + m.left, p.top + m.top + crossOffset else p.left + m.left + crossOffset, cursor + m.top
                if isStack then cursor <- cursor + (if horizontal then m.left + child.layout.width + m.right else m.top + child.layout.height + m.bottom) + spacing
                { child with layout = { child.layout with x = x; y = y } })
            { node with layout = { node.layout with width = w; height = h }; children = children }
        root |> measure |> arrange viewportWidth viewportHeight None None
