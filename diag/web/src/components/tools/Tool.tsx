"use client";
import type { AgentReport } from "@/lib/core/report";
import type { TestTool } from "@/lib/core/tests";
import { KeyboardTool } from "./Keyboard";
import { PointerTool } from "./Pointer";
import { ScreenTool } from "./Screen";
import { CameraTool, MicrophoneTool, SpeakerTool } from "./Media";
import { NetworkTool } from "./Network";

/** What a test really observed. "ready" = enough was performed for a pass; "missing" says what is still to do. */
export interface Evidence { ready: boolean; missing: string; detail: string; measurements: Record<string, string | number | boolean> }
export interface ToolProps { onEvidence: (e: Evidence) => void; report: AgentReport }

export function Tool({ tool, testId, ...p }: ToolProps & { tool: TestTool; testId: string }) {
  switch (tool) {
    case "keyboard": return <KeyboardTool {...p} />;
    case "pointer": return <PointerTool {...p} mouse={testId === "Mouse"} />;
    case "pattern": return <ScreenTool {...p} colours={false} />;
    case "colour": return <ScreenTool {...p} colours />;
    case "camera": return <CameraTool {...p} />;
    case "speaker": return <SpeakerTool {...p} />;
    case "microphone": return <MicrophoneTool {...p} />;
    case "network": return <NetworkTool {...p} />;
    default: return null;
  }
}
