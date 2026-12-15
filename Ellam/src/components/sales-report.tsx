"use client";
import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";

type Counts = { opportunities: number; identified: number; qualified: number; proposal: number; negotiation: number; won: number; lost: number; open: number; inProgress: number; completed: number; cancelled: number; expectedValueTotal: number; wonExpectedValue: number; decided: number; winRatePercent: number | null };
export function SalesReport() {
  const [counts, setCounts] = useState<Counts | null>(null); const [message, setMessage] = useState("در حال دریافت گزارش...");
  const [from, setFrom] = useState(""); const [to, setTo] = useState("");
  useEffect(() => { const controller = new AbortController(); async function load() { try {
    const params = new URLSearchParams(); if (from) params.set("from", from); if (to) params.set("to", to);
    const response = await apiFetch(`/api/v1/reports/sales?${params}`, { signal: controller.signal });
    if (response.status === 401) { setMessage("برای مشاهده گزارش وارد حساب شوید."); return; }
    if (response.status === 403) { setMessage("نقش شما مجوز مشاهده این گزارش را ندارد."); return; }
    if (response.status === 400) { setCounts(null); setMessage("بازه تاریخ معتبر نیست؛ شروع را قبل از پایان انتخاب کنید (حداکثر ۱۰ سال)."); return; }
    if (!response.ok) throw new Error(); const result: Counts = await response.json(); if (controller.signal.aborted) return; setCounts(result); setMessage("");
  } catch { if (!controller.signal.aborted) setMessage("دریافت گزارش ممکن نشد؛ اتصال سرور را بررسی کنید."); } }
  void load(); return () => controller.abort(); }, [from, to]);
  const rows = counts ? [
    ["کل فرصت‌ها", counts.opportunities], ["شناسایی‌شده", counts.identified], ["واجد شرایط", counts.qualified], ["پیشنهاد", counts.proposal], ["مذاکره", counts.negotiation], ["موفق", counts.won], ["ازدست‌رفته", counts.lost], ["مختومه (موفق + ازدست‌رفته)", counts.decided], ["نرخ برد از فرصت‌های مختومه", counts.winRatePercent == null ? "داده کافی نیست" : `${counts.winRatePercent.toLocaleString("fa-IR")}٪`], ["ارزش برآوردی کل فرصت‌ها", counts.expectedValueTotal.toLocaleString("fa-IR")], ["ارزش برآوردی فرصت‌های موفق", counts.wonExpectedValue.toLocaleString("fa-IR")], ["وظایف باز", counts.open], ["وظایف در حال انجام", counts.inProgress], ["وظایف تکمیل‌شده", counts.completed], ["وظایف لغوشده", counts.cancelled],
  ] as const : [];
  return <main className="page-content"><div className="breadcrumbs"><Link href="/">پیشخوان</Link> / گزارش‌ها / عملکرد فروش</div><div className="page-heading"><div><h1>عملکرد فروش</h1><p>وضعیت فعلی فرصت‌ها و وظایف ایجادشده در بازه انتخابی. مراحل تاریخی ذخیره نشده‌اند؛ نرخ برد، قیف تبدیل نیست.</p></div></div><section className="panel"><div className="dialog-fields"><label className="form-field">از تاریخ<input type="date" value={from} onChange={e => setFrom(e.target.value)}/></label><label className="form-field">تا تاریخ<input type="date" value={to} onChange={e => setTo(e.target.value)}/></label></div></section>{message && <div className="notice" role="status">{message}</div>}<section className="panel table-panel"><div className="panel-header"><h2>شاخص‌های ثبت‌شده</h2></div><div className="table-wrap"><table><thead><tr><th>شاخص</th><th>مقدار</th></tr></thead><tbody>{rows.map(([label, value]) => <tr key={label}><td>{label}</td><td>{typeof value === "number" ? value.toLocaleString("fa-IR") : value}</td></tr>)}</tbody></table></div></section></main>;
}
