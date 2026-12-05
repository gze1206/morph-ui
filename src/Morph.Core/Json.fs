namespace Morph.Core

open System.Text.Json

module Json =
    let serialize document = JsonSerializer.Serialize(document, JsonSerializerOptions(WriteIndented = true, NewLine = "\n"))
