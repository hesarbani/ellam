"use client";

import { useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";

type Crawl = { failedPages?: number; nextAttemptAt?: string; canResume?: boolean; status: string; processedPages: number; discoveredPages?: number; stopReason?: string | null };
type State = { kind: "loading" } | { kind: "error" } | { kind: "empty" } | { kind: "ready"; crawl: Crawl };
const labels: Record<string, string> = {
  Pending: "در صف", Running: "فعال یا در انتظار", Paused: "توقف موقت",
  Stopped: "متوقف‌شده", Completed: "تکمیل‌شده", Cancelled: "لغوشده",
};

export function SourceCrawlStatus({ sourceId, sourceName, onOpen, refreshKey }: { sourceId: string; sourceName: string; onOpen: () => void; refreshKey: number }) {
  const [state, setState] = useState<State>({ kind: "loading" });
  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    async function refresh() {
      try {
        const response = await apiFetch(`/api/v1/sources/${sourceId}/crawl-runs?page=1&pageSize=1&activeFirst=true`, { signal: controller.signal });
        if (!response.ok) throw new Error("Crawl status unavailable");
        const data: { items: Crawl[] } = await response.json();
        if (!controller.signal.aborted) setState(data.items.length ? { kind: "ready", crawl: data.items[0] } : { kind: "empty" });
      } catch {
        if (!controller.signal.aborted) setState({ kind: "error" });
      } finally {
        if (!controller.signal.aborted) timer = setTimeout(refresh, 15000);
      }
    }
    void refresh();
    return () => { controller.abort(); clearTimeout(timer); };
  }, [sourceId, refreshKey]);

  if (state.kind === "loading") return <span>در حال دریافت…</span>;
  if (state.kind === "error") return <button type="button" className="text-indigo-600 underline" onClick={onOpen}>وضعیت نامشخص، بررسی اجراها</button>;
  if (state.kind === "empty") return <button type="button" className="text-indigo-600 underline" onClick={onOpen}>بدون سابقه خزش</button>;
  const { crawl } = state;
  const active = crawl.status === "Running" || crawl.status === "Pending";
  return <button type="button" onClick={onOpen} aria-label={`وضعیت و تاریخچه خزش ${sourceName}`} className="text-right">
    <span className={`inline-flex items-center gap-1.5 rounded-full px-2 py-1 text-xs font-medium ${active ? "bg-emerald-50 text-emerald-700" : crawl.status === "Stopped" ? "bg-red-50 text-red-700" : "bg-slate-100 text-slate-700"}`}>
      <span aria-hidden="true" className={`h-2 w-2 rounded-full ${active ? "bg-emerald-500" : crawl.status === "Stopped" ? "bg-red-500" : "bg-slate-400"}`}/>{labels[crawl.status] ?? "وضعیت نامشخص"}
    </span>
    <span className="mt-1 block text-xs text-slate-500">{crawl.processedPages.toLocaleString("fa-IR")} صفحه پردازش‌شده{crawl.discoveredPages !== undefined ? ` از ${crawl.discoveredPages.toLocaleString("fa-IR")} کشف‌شده` : ""}</span>
    {!!crawl.failedPages && <span className="block text-xs text-red-700">{crawl.failedPages.toLocaleString("fa-IR")} صفحه ناموفق</span>}
    {crawl.canResume && <span className="block text-xs text-indigo-700">قابل ادامه</span>}
    {active && crawl.nextAttemptAt && <span className="block text-xs text-slate-500">نوبت صف {new Date(crawl.nextAttemptAt).toLocaleString("fa-IR")}</span>}
  </button>;
}
