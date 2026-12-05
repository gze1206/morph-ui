namespace Morph.Core

module Assets =
    type ImageAsset = { Path: string; Width: int; Height: int; Slice: (int * int * int * int) option }
