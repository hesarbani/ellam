"use client";
import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";

type Overview = { products: number; organizations: number; contacts: number; draftCampaigns: number };
export function OverviewReport() {
  const [data, setData] = useState<Overview | null>(null);
  const [message, setMessage] = useState("در حال دریافت گزارش...");
  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/reports/overview", { signal: controller.signal }).then(async (response) => {
      if (response.status === 401) { setMessage("برای مشاهده گزارش وارد حساب شوید."); return; }
      if (!response.ok) throw new Error("Report request failed");
      setData(await response.json()); setMessage("");
    }).catch(() => { if (!controller.signal.aborted) setMessage("دریافت گزارش ممکن نشد؛ اتصال سرور را بررسی کنید."); });
    return () => controller.abort();
  }, []);
  const rows = data ? [
    ["محصولات ثبت‌شده", data.products],
    ["کسب‌وکارهای ثبت‌شده", data.organizations],
    ["مخاطبان ثبت‌شده", data.contacts],
    ["کمپین‌های پیش‌نویس", data.draftCampaigns],
  ] as const : [];
  return <main className="page-content"><div className="breadcrumbs"><Link href="/">پیشخوان</Link> / گزارش‌ها / نمای کلی</div><div className="page-heading"><div><h1>نمای کلی</h1><p>شمارش اطلاعات ثبت‌شده در پایگاه داده؛ این گزارش عملکرد فروش یا نرخ پاسخ را محاسبه نمی‌کند.</p></div></div>{message && <div className="notice" role="status">{message}</div>}<section className="panel table-panel"><div className="panel-header"><h2>اطلاعات ثبت‌شده</h2></div><div className="table-wrap"><table><thead><tr><th>شاخص</th><th>تعداد فعلی</th></tr></thead><tbody>{rows.map(([label, count]) => <tr key={label}><td>{label}</td><td>{count.toLocaleString("fa-IR")}</td></tr>)}</tbody></table></div></section></main>;
}
