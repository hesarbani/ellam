"use client";

import { useEffect, useState } from "react";
import { Pagination } from "@/components/pagination";
import { apiFetch } from "@/lib/api";

type Phone = { number: string; origin: string; sourceUrl: string | null; observedAt: string | null };
type PhonePage = { items: Phone[]; total: number; page: number; pageSize: number };

function SourceLink({ url }: { url: string | null }) {
  if (!url) return <>منبع ثبت نشده</>;
  let safe = false;
  try { const parsed = new URL(url); safe = parsed.protocol === "http:" || parsed.protocol === "https:"; } catch { /* Show malformed addresses as text. */ }
  return safe ? <a href={url} target="_blank" rel="noopener noreferrer">مشاهده صفحه منبع</a> : <span dir="ltr" style={{ overflowWrap: "anywhere" }}>{url}</span>;
}

export function OrganizationPhoneList({ id, refreshVersion }: { id: string; refreshVersion: number }) {
  const [page, setPage] = useState(1);
  const [result, setResult] = useState<PhonePage | null>(null);
  const [error, setError] = useState("");
  useEffect(() => {
    const controller = new AbortController();
    void (async () => {
      try {
        const response = await apiFetch(`/api/v1/organizations/${encodeURIComponent(id)}/phones?page=${page}&pageSize=10`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const data = await response.json() as PhonePage;
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(data.total / data.pageSize));
        if (page > last) { setPage(last); return; }
        setResult(data); setError("");
      } catch { if (!controller.signal.aborted) { setResult(null); setError("دریافت شماره‌های تماس ممکن نشد."); } }
    })();
    return () => controller.abort();
  }, [id, page, refreshVersion]);
  return <section className="dialog-fields" style={{ display: "block" }} aria-labelledby="organization-phones-title">
    <h3 id="organization-phones-title">شماره‌های تماس</h3>
    <p>ثبت شماره به معنی مجوز تماس یا ارسال پیام نیست.</p>
    {error ? <p role="alert">{error}</p> : !result ? <p role="status">در حال دریافت شماره‌ها...</p> : result.items.length === 0 ? <p>شماره‌ای ثبت نشده است.</p> : <>
      <div className="table-wrap"><table><thead><tr><th>شماره</th><th>نحوه ثبت</th><th>منبع</th><th>زمان مشاهده</th></tr></thead><tbody>{result.items.map((phone, index) => <tr key={`${phone.number}-${index}`}><td dir="ltr">{phone.number}</td><td>{phone.origin === "Discovered" ? "استخراج‌شده" : phone.origin === "Legacy" ? "دستی یا ثبت قبلی" : phone.origin}</td><td><SourceLink url={phone.sourceUrl}/></td><td>{phone.observedAt && !Number.isNaN(Date.parse(phone.observedAt)) ? new Date(phone.observedAt).toLocaleString("fa-IR") : "ثبت نشده"}</td></tr>)}</tbody></table></div>
      <Pagination page={result.page} pageSize={result.pageSize} total={result.total} onPageChange={(next) => { setResult(null); setPage(next); }}/>
    </>}
  </section>;
}
