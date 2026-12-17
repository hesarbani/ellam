import type { Metadata } from "next";
import { Suspense } from "react";
import "@fontsource/vazirmatn/400.css";
import "@fontsource/vazirmatn/500.css";
import "@fontsource/vazirmatn/700.css";
import { AppShell } from "@/components/app-shell";
import "./globals.css";

export const metadata: Metadata = {
  title: "اعلام | پلتفرم فروش هوشمند",
  description: "سامانه مدیریت فروش هوشمند اعلام",
};

export default function RootLayout({ children }: { children: React.ReactNode }) {
  return <html lang="fa" dir="rtl"><body><Suspense fallback={<p role="status">در حال بارگذاری…</p>}><AppShell>{children}</AppShell></Suspense></body></html>;
}
