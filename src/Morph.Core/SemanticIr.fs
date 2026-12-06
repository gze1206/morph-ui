namespace Morph.Core

open System
open System.Collections.Generic

module internal SemanticIr =
    type SemanticNode =
        { Id: string
          AuthoredName: string option
          Kind: string
          LayoutSpec: LayoutSpec
          OffsetX: float
          OffsetY: float
          Style: Style
          Text: string
          Icon: string
          Events: Events
          Grid: GridInfo
          Bind: Binding
          Children: SemanticNode list }

    type SemanticDocument =
        { Name: string
          Viewport: Viewport
          Root: SemanticNode }

    let normalize name width height (root: Node) =
        if root.kind <> "panel" then invalidArg "root" "root must be a panel"
        let seen = HashSet<string>(StringComparer.Ordinal)

        let rec visit parent index (node: Node) =
            let authoredName, part =
                if node.id = "" then None, "i" + string index
                else Some node.id, "n" + Uri.EscapeDataString node.id
            let id = parent + "/" + part
            if not (seen.Add id) then invalidArg "root" ("duplicate node name: " + id)

            { Id = id
              AuthoredName = authoredName
              Kind = node.kind
              LayoutSpec = node.spec
              OffsetX = node.layout.x
              OffsetY = node.layout.y
              Style = node.style
              Text = node.text
              Icon = node.icon
              Events = node.events
              Grid = node.grid
              Bind = node.bind
              Children = node.children |> List.mapi (visit id) }

        { Name = name
          Viewport = { width = width; height = height }
          Root = visit (Uri.EscapeDataString name) 0 root }

    let analyzeBindings (document: SemanticDocument) =
        let rec visit (node: SemanticNode) =
            let binding = node.Bind
            let own =
                if isNull (box binding) then []
                else
                    let text =
                        if isNull binding.text then []
                        else
                            System.Text.RegularExpressions.Regex.Matches(binding.text, @"\{([^{}]+)\}")
                            |> Seq.cast<System.Text.RegularExpressions.Match>
                            |> Seq.map (fun m -> m.Groups[1].Value)
                            |> Seq.distinct
                            |> Seq.map (fun key -> key, node.Id, "text")
                            |> Seq.toList
                    let field name value = if isNull value then [] else [value, node.Id, name]
                    text @ field "width" binding.width @ field "visible" binding.visible @ field "image" binding.image
            own @ (node.Children |> List.collect visit)
        visit document.Root
    let lowerToUilV1 (document: SemanticDocument) =
        let rec toLayoutNode (node: SemanticNode) : Node =
            { spec = node.LayoutSpec
              id = node.Id
              kind = node.Kind
              // Measurement computes both dimensions from the layout spec.
              layout = { x = node.OffsetX; y = node.OffsetY; width = 0.; height = 0. }
              style = node.Style
              text = node.Text
              icon = node.Icon
              events = node.Events
              grid = node.Grid
              bind = node.Bind
              children = List.map toLayoutNode node.Children }

        let viewport = document.Viewport
        let root =
            document.Root
            |> toLayoutNode
            |> LayoutCombinators.resolve viewport.width viewport.height
        { version = 1
          name = document.Name
          viewport = viewport
          root = root }

