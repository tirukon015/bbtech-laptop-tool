import type { Metadata, Viewport } from "next";
import { headers } from "next/headers";
import type { ReactNode } from "react";
import "./globals.css";
import { AppFrame } from "@/components/AppFrame";

export const metadata: Metadata = { title: "BBTECH DIAG", description: "Computer inspection and diagnostics", manifest: "/manifest.webmanifest", icons: { icon: "/bbtech-logo.webp" }, robots: { index: false, follow: false } };
export const viewport: Viewport = { themeColor: [{ media: "(prefers-color-scheme: light)", color: "#ffffff" }, { media: "(prefers-color-scheme: dark)", color: "#12202c" }] };

export default async function Layout({ children }: { children: ReactNode }) {
  await headers(); // rendered per request, so every page carries its own CSP nonce (src/proxy.ts)
  return <html lang="en"><body><AppFrame>{children}</AppFrame></body></html>;
}
