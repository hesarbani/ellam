"use client";

import { useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";
import { InfrastructureStatus } from "./infrastructure-status";

type Agent = {
  kind: string;
  maxAttempts: number;
  leaseSeconds: number;
  concurrency: number;
  jobs: Record<string, number>;
};

export function WorkspaceView() {
  const [reload, setReload] = useState(0);
  const [result, setResult] = useState<{ version: number; items?: Agent[]; error?: string }>();
  useEffect(() => {
    const controller = new AbortController();
    async function load() {
      try {
        const response = await apiFetch("/api/v1/workspace-views/agents", { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 403 ? "نقش شما به این بخش دسترسی ندارد." : "دریافت اطلاعات ممکن نشد.");
        const items: Agent[] = await response.json();
        if (!controller.signal.aborted) setResult({ version: reload, items });
      } catch (e) {
        if (!controller.signal.aborted) setResult({ version: reload, error: e instanceof Error ? e.message : "خطای ارتباط" });
      }
    }
    void load();
    return () => controller.abort();
  }, [reload]);
  const current = result?.version === reload ? result : undefined;
  return <main className="page-content">
    <div className="page-heading">
      <h1>پردازشگرهای ثبت‌شده</h1>
      <button type="button" className="button button-secondary" onClick={() => setReload(x => x + 1)}>به‌روزرسانی</button>
    </div>
    {!current ? <p role="status">در حال دریافت اطلاعات…</p> : current.error ? <p role="alert">{current.error}</p> : <>
      <InfrastructureStatus refresh={reload} />
      <section className="panel table-panel">
        <div className="table-wrap">
          <table>
            <thead><tr><th>پردازشگر</th><th>هم‌زمانی</th><th>سقف تلاش</th><th>مهلت (ثانیه)</th><th>در صف / در اجرا</th><th>نیازمند بررسی</th></tr></thead>
            <tbody>{current.items?.map(x => <tr key={x.kind}>
              <td dir="ltr">{x.kind}</td><td>{x.concurrency}</td><td>{x.maxAttempts}</td><td>{x.leaseSeconds}</td>
              <td>{x.jobs.Pending ?? 0} / {x.jobs.Leased ?? 0}</td>
              <td>{(x.jobs.DeadLetter ?? 0) + (x.jobs.NeedsReview ?? 0)}</td>
            </tr>)}</tbody>
          </table>
        </div>
        {!current.items?.length && <div className="empty-state">موردی پیدا نشد.</div>}
      </section>
    </>}
  </main>;
}
