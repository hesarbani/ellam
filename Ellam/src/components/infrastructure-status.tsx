"use client";

import { useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";

type Snapshot = {
  started: string;
  now: string;
  alerts: string[];
  http: {
    total: number;
    failed: number;
    rejected: number;
    throttled: number;
    slow: number;
    meanMs: number;
  };
  queue: { overdue: number; expired: number; review: number; dead: number };
  workers: { kind: string; lastSeen: string | null; stale: boolean }[];
};

const labels: Record<string, string> = {
  QUEUE_DELAY: "تأخیر بیش از پنج دقیقه در صف",
  EXPIRED_LEASE: "انقضای مهلت پردازش",
  REVIEW_REQUIRED: "نیاز به بازبینی",
  DEAD_LETTER: "کار ناموفق نهایی",
  WORKER_STALE: "قطع علامت فعالیت پردازشگر",
  HTTP_ERRORS: "افزایش خطاهای سرویس",
};
const date = (v: string) => new Date(v).toLocaleString("fa-IR");

export function InfrastructureStatus({ refresh }: { refresh: number }) {
  const [snapshot, show] = useState<Snapshot>();
  const [error, warn] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    let timer: ReturnType<typeof setTimeout>;
    async function read() {
      try {
        const response = await apiFetch("/api/v1/operations/metrics", {
          signal: controller.signal,
        });
        if (!response.ok) throw Error();
        const data: Snapshot = await response.json();
        if (!controller.signal.aborted) {
          show(data);
          warn("");
        }
      } catch {
        if (!controller.signal.aborted)
          warn(
            "دریافت وضعیت تازه ممکن نشد. دسترسی و اتصال سرویس را بررسی کنید.",
          );
      } finally {
        if (!controller.signal.aborted) timer = setTimeout(read, 30000);
      }
    }
    void read();
    return () => {
      controller.abort();
      clearTimeout(timer);
    };
  }, [refresh]);
  if (!snapshot)
    return (
      <p role="status" className="notice">
        {error || "دریافت وضعیت پردازشگرها…"}
      </p>
    );
  const { http, queue, workers, alerts } = snapshot;
  const stats = [
    ["درخواست", http.total],
    ["خطای سرویس", http.failed],
    ["رد دسترسی", http.rejected],
    ["محدودیت نرخ", http.throttled],
    ["بیش از ۳ ثانیه", http.slow],
    ["میانگین زمان (میلی‌ثانیه)", http.meanMs],
    ["کار معوق", queue.overdue],
    ["مهلت منقضی", queue.expired],
    ["نیازمند بازبینی", queue.review],
    ["ناموفق نهایی", queue.dead],
  ] as const;
  return (
    <section className="panel mb-5 p-5 space-y-4" aria-label="پایش زیرساخت">
      <h2 className="font-bold">سلامت سرویس و صف</h2>
      <p className="text-sm">
        آمار درخواست‌های این نمونه از {date(snapshot.started)} · آخرین بررسی{" "}
        {date(snapshot.now)}
      </p>
      {error && (
        <p role="alert" className="form-error">
          {error}
        </p>
      )}
      {!!alerts.length && (
        <p className="notice" role="status">
          {alerts.map((code) => labels[code] ?? code).join(" · ")}
        </p>
      )}
      <dl className="grid gap-3 grid-cols-2 md:grid-cols-3 lg:grid-cols-5">
        {stats.map(([label, value]) => (
          <div key={label} className="bg-slate-50 p-3 rounded-xl">
            <dt className="text-sm text-slate-600">{label}</dt>
            <dd className="font-bold text-lg">
              {value.toLocaleString("fa-IR")}
            </dd>
          </div>
        ))}
      </dl>
      <details>
        <summary>آخرین فعالیت پردازشگرها</summary>
        {workers.map((w) => (
          <p key={w.kind} className="my-2 flex gap-2 flex-wrap justify-between">
            <bdi dir="ltr">{w.kind}</bdi>
            <span>
              {w.stale ? "نیازمند بررسی · " : ""}
              {w.lastSeen ? date(w.lastSeen) : "هنوز فعالیتی ثبت نشده"}
            </span>
          </p>
        ))}
      </details>
    </section>
  );
}
