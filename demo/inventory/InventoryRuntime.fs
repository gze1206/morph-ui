module Inventory

open InventoryComponents
open InventoryTheme

let columns = InventoryPanel.columns
let sortOptions = InventoryPanel.sortOptions
let inventoryViewportWithButtons slotSize columns count width height options =
    let context = viewport slotSize columns count width height (List.length options)
    InventoryPanel.panel context options |> viewportDocument context
let inventoryViewport slotSize columns count width height = inventoryViewportWithButtons slotSize columns count width height sortOptions
let inventoryWithSize slotSize columns count = inventoryViewport slotSize columns count 1920. 1080.
let inventory columns count = inventoryViewport slotSize columns count 1280. 720.
