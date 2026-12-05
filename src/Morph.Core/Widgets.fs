namespace Morph.Core

/// Declarative wrappers around the existing UIL builders.
module Widgets =
    type Prop =
        | Width of float | Height of float | Padding of float | Gap of float
        | Background of string | Color of string | FontSize of float | TextAlign of string | VerticalAlign of string
        | Image of string | ImageAsset of Assets.ImageAsset | Slice of float * float * float * float | Tint of string
        | Id of string | OnClick of string | Columns of int
        | CellWidth of float | CellHeight of float | X of float | Y of float
        | BindText of string | BindImage of string | BindWidth of string | BindVisible of string
        | Sizing of Size * Size | Children of Node list

    let width x = Width x
    let height x = Height x
    let padding x = Padding x
    let gap x = Gap x
    let background x = Background x
    let color x = Color x
    let fontSize x = FontSize x
    let textAlign x = TextAlign x
    let verticalAlign x = VerticalAlign x
    let image x = Image x
    let imageOf x = ImageAsset x
    let imageOfAt prefix (asset: Assets.ImageAsset) = ImageAsset { asset with Path = prefix + asset.Path }
    let Positioned left top node = UI.position left top node
    let AlignTopRight containerWidth right top (node: Node) = Positioned (containerWidth - right - node.layout.width) top node
    let AlignBottomRight containerWidth containerHeight right bottom (node: Node) =
        Positioned (containerWidth - right - node.layout.width) (containerHeight - bottom - node.layout.height) node
    let slice (l,t,r,b) = Slice(l,t,r,b)
    let tint x = Tint x
    let id x = Id x
    let onClick x = OnClick x
    let columns x = Columns x
    let cellWidth x = CellWidth x
    let cellHeight x = CellHeight x
    let x value = X value
    let y value = Y value
    let bindText x = BindText x
    let bindImage x = BindImage x
    let bindWidth x = BindWidth x
    let bindVisible x = BindVisible x
    let sizing w h = Sizing(w,h)
    let children value = Children value

    let private apply node props =
        (node, props) ||> List.fold (fun n p ->
            match p with
            | Width v -> { n with spec = { n.spec with width = Fixed v }; layout = { n.layout with width = v } }
            | Height v -> { n with spec = { n.spec with height = Fixed v }; layout = { n.layout with height = v } }
            | Padding v -> UI.inset v n
            | Gap v -> { n with spec = { n.spec with flow = match n.spec.flow with Row _ -> Row v | Column _ -> Column v | other -> other } }
            | Background v -> UI.background v n | Color v -> UI.color v n | FontSize v -> UI.fontSize v n
            | TextAlign v -> UI.textAlign v n | VerticalAlign v -> UI.verticalAlign v n
            | Image v -> UI.image v n | ImageAsset v -> UI.useImage v n | Slice (l,t,r,b) -> UI.slice (l,t,r,b) n | Tint v -> UI.tint v n
            | Id v -> UI.named v n | OnClick v -> { n with events = { click = v } }
            | BindText v -> UI.bindText v n | BindImage v -> UI.bindImage v n
            | BindWidth v -> UI.bindWidth v n | BindVisible v -> UI.bindVisible v n
            | X v -> UI.position v n.layout.y n | Y v -> UI.position n.layout.x v n
            | Sizing (w,h) -> UI.sizing w h n
            | Children nodes -> { n with children = nodes }
            | Columns _ | CellWidth _ | CellHeight _ -> n)
    let private last chooser fallback props = props |> List.choose chooser |> List.tryLast |> Option.defaultValue fallback
    let private g props = last (function Gap v -> Some v | _ -> None) 0. props
    let Panel props children = apply (UI.panel 0. 0. children) props
    let Row props children = apply (UI.rowPanel 0. children) props
    let Column props children = apply (UI.columnPanel 0. children) props
    let Grid props children =
        let cols = last (function Columns v -> Some v | _ -> None) 1 props
        let cw = last (function CellWidth v -> Some v | _ -> None) 0. props
        let ch = last (function CellHeight v -> Some v | _ -> None) 0. props
        apply (UI.grid cols cw ch (g props) (g props) children) props
    let Wrap props children =
        let w = last (function Width v -> Some v | _ -> None) 0. props
        apply (UI.panel 0. 0. (UI.wrap w (g props) (g props) children) |> UI.sizing Hug Hug) props
    let Text text props = apply (UI.label 0. 0. text) props
    let Button text props = apply (UI.button 0. 0. text null) props
    let Icon name props = apply (UI.icon 0. 0. name) props
    let Spacer props = Panel props []
