namespace Morph.Core

open System.Text.Json.Serialization

[<CLIMutable>]
type Layout =
    { x: float
      y: float
      width: float
      height: float }

[<CLIMutable>]
type Style =
    { [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)>]
      clip: bool
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      background: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      color: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      fontSize: System.Nullable<float>
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      image: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      imageSlice: float array
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      imageTint: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      textAlign: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      verticalAlign: string }

[<CLIMutable>]
type GridInfo =
    { columns: int
      cellWidth: float
      cellHeight: float
      gapX: float
      gapY: float }

[<CLIMutable>]
type Events = { click: string }

[<CLIMutable>]
type Binding =
    { [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      text: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      width: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      visible: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      image: string }

type Size = Fixed of float | Hug | Fill of float | Percent of float

type Flow = Absolute | Row of float | Column of float

type Edges = { top: float; right: float; bottom: float; left: float }

type Justify = Start | Center | End | SpaceBetween
type Align = CrossStart | CrossCenter | CrossEnd | Stretch

type LayoutSpec = { width: Size; height: Size; padding: float; paddingEdges: Edges option; margin: Edges; justify: Justify; align: Align; minWidth: float; maxWidth: float; minHeight: float; maxHeight: float; flow: Flow }

[<CLIMutable>]
type Node =
    { [<JsonIgnore>]
      spec: LayoutSpec
      id: string
      kind: string
      layout: Layout
      style: Style
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      text: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      icon: string
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      events: Events
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      grid: GridInfo
      [<JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)>]
      bind: Binding
      children: Node list }

[<CLIMutable>]
type Viewport = { width: float; height: float }

[<CLIMutable>]
type Document =
    { version: int
      name: string
      viewport: Viewport
      root: Node }
