/** The Windows tool's PhysicalConditionDetails, by the names ITMS receives. */
export const CONDITION_FIELDS = [
  { key: "screen", label: "Screen", options: ["No damage", "Light scratches", "Deep scratches", "Cracked", "Pressure marks"] },
  { key: "lid_cover", label: "Lid or rear cover", options: ["No damage", "Light scratches", "Deep scratches", "Dented", "Bent"] },
  { key: "palm_rest", label: "Palm rest and trackpad", options: ["No damage", "Light wear", "Scratched", "Dented", "Trackpad damaged"] },
  { key: "keyboard", label: "Keyboard", options: ["No damage", "Shiny keys", "Damaged keys", "Liquid marks"] },
  { key: "bottom_cover", label: "Bottom cover", options: ["No damage", "Light scratches", "Deep scratches", "Dented", "Bent"] },
  { key: "hinges", label: "Hinges or stand", options: ["Firm", "Loose", "Stiff", "Broken"] },
  { key: "missing_screws", label: "Missing screws or parts", options: ["None", "Screws missing", "Parts missing"] },
  { key: "rubber_feet", label: "Rubber feet", options: ["Complete", "Worn", "Missing"] },
  { key: "port_damage", label: "Ports", options: ["No damage", "Loose port", "Damaged port", "Corrosion"] },
  { key: "missing_keys", label: "Missing keys", options: ["None", "Keys missing"] },
] as const;
export type ConditionKey = (typeof CONDITION_FIELDS)[number]["key"];

export const DEFECT_TYPES = [
  "Screen scratch", "Screen crack", "Body scratch", "Dent", "Bent chassis", "Broken hinge", "Keyboard damage", "Trackpad damage",
  "Port damage", "Camera damage", "Speaker damage", "Missing screws or components", "Liquid damage", "Other",
] as const;
export const SERVICE_KINDS = [
  "Confirmed repair history", "Reported by customer or seller", "Inspector observation", "Repair needed", "Service recommendation", "Repair verified after retest",
] as const;
