"use client";

import { useEffect, useState } from "react";
import { PriceHistory } from "@/components/price-history";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Product = { id: string; name: string; kind: string; pricingRule: string; priceAmount: number | null; priceModel: string; priceUnit: string; currencyCode: string | null; minimumOrderQuantity: number; priceValidFrom: string | null; priceValidTo: string | null; status: string; updatedAt: string };
type Result = { items: Product[]; total: number; pageSize: number };
type Quote = { revision: number; unitPrice: number | null; tierFrom: number | null; total: number | null; currencyCode: string | null; priceUnit: string; quantity: number; isEligible: boolean; reason: string | null };
const kinds: Record<string, string> = { Physical: "کالای فیزیکی", Digital: "محصول دیجیتال", Service: "خدمت" };
const statuses: Record<string, string> = { Active: "فعال", Review: "در بازبینی", Draft: "پیش‌نویس", Archived: "بایگانی‌شده" };

export function PricingPage() {
  const [selected, setSelected] = useState<Product>();
  const [refresh, setRefresh] = useState(0);
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Product[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [quantities, setQuantities] = useState<Record<string, string>>({});
  const [quotes, setQuotes] = useState<Record<string, Quote>>({});
  const [quoteBusy, setQuoteBusy] = useState<string | null>(null);

  async function preview(item: Product) {
    const raw = (quantities[item.id] ?? String(item.minimumOrderQuantity)).replace(/[۰-۹٠-٩]/g, digit => String("۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩".indexOf(digit) % 10)).replace(/٫/g, ".");
    const quantity = Number(raw);
    if (!Number.isFinite(quantity) || quantity <= 0) { setError("تعداد باید عدد مثبت باشد."); return; }
    setQuoteBusy(item.id); setError("");
    try {
      const response = await apiFetch(`/api/v1/products/${item.id}/price-preview?quantity=${encodeURIComponent(quantity)}`);
      if (!response.ok) { setError("پیش‌نمایش قیمت دریافت نشد؛ اطلاعات را تازه کنید."); return; }
      const quote: Quote = await response.json();
      setQuotes(current => ({ ...current, [item.id]: quote }));
    } catch { setError("اتصال به سرور برقرار نشد."); }
    finally { setQuoteBusy(null); }
  }

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError(""); setItems([]);
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "20", search: query.trim() });
        const response = await apiFetch(`/api/v1/lists/products?${params}`, { signal: controller.signal });
        if (controller.signal.aborted) return;
        if (!response.ok) {
          setError(response.status === 401 ? "برای مشاهده اطلاعات ابتدا وارد حساب شوید." : "دریافت اطلاعات ممکن نشد.");
          return;
        }
        const result: Result = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch {
        if (!controller.signal.aborted) setError("اتصال به سرور برقرار نشد.");
      } finally {
        if (!controller.signal.aborted) setLoading(false);
      }
    }, 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [page, query, refresh]);

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / محصولات / قواعد قیمت</div>
    <div className="page-heading"><div><h1>قواعد قیمت محصولات</h1><p>قاعده قیمت ثبت‌شده برای محصولات و خدمات.</p></div></div>
    <div className="notice"><p>قیمت ثابت یا پلکانی را برای تعداد دلخواه پیش‌نمایش کنید. قیمت توافقی به تأیید انسانی نیاز دارد؛ این پیش‌نمایش پیشنهاد فروش یا ارسال پیام نیست. برای مشاهده سوابق و ویرایش پلکان‌ها، محصول را انتخاب کنید.</p></div>
    {error && <div className="notice" role="alert">{error}</div>}
    {selected && <PriceHistory item={selected} key={selected.id} onClose={() => setSelected(undefined)}
      onSaved={() => {setSelected(undefined); setItems([]); setQuotes({}); setRefresh(n => n + 1);}}/>}
    <section className="panel table-panel">
      <div className="panel-header"><h2>محصولات</h2><label className="search-box"><span className="sr-only">جستجوی نام یا توضیح محصول</span><input maxLength={150} value={query} onChange={(event) => { setSelected(undefined); setPage(1); setItems([]); setLoading(true); setQuery(event.target.value); }} placeholder="جستجوی نام یا توضیح محصول"/></label></div>
      <div className="table-wrap"><table><thead><tr><th>محصول</th><th>مدل و نرخ</th><th>حداقل / اعتبار</th><th>شرایط تکمیلی</th><th>پیش‌نمایش مبلغ</th><th>وضعیت</th></tr></thead>
        <tbody>{!loading && items.map((item) => <tr key={item.id}><td><button className="text-link" onClick={() => {setSelected(item); window.scrollTo({top:0});}}>{item.name} · پلکان و سوابق</button><small className="table-subtitle">{kinds[item.kind] ?? item.kind}</small></td><td>{item.priceModel === "Negotiated" ? "توافقی" : item.priceAmount == null ? "مبلغ ثبت نشده" : `${item.priceAmount.toLocaleString("fa-IR")} ${item.currencyCode === "IRT" ? "تومان" : item.currencyCode === "IRR" ? "ریال" : "ارز نامشخص"}`}<small className="table-subtitle">{item.priceModel === "Negotiated" ? "" : `به‌ازای ${item.priceUnit || "واحد نامشخص"}`}</small></td><td>حداقل {item.minimumOrderQuantity}<small className="table-subtitle">{item.priceValidFrom || item.priceValidTo ? `${item.priceValidFrom ?? "بدون شروع"} تا ${item.priceValidTo ?? "بدون پایان"}` : "بدون محدودیت زمانی"}</small></td><td>{item.pricingRule || "—"}</td><td><div className="row-actions"><input aria-label={`تعداد ${item.name}`} type="number" min="0.001" step="0.001" disabled={quoteBusy !== null} value={quantities[item.id] ?? String(item.minimumOrderQuantity)} onChange={event => {const raw = event.target.value; setQuotes(current => {const copy = {...current}; delete copy[item.id]; return copy;}); setQuantities(current => ({ ...current, [item.id]: raw }));}} style={{ width: 90 }} /><button className="button button-secondary" type="button" disabled={quoteBusy !== null} onClick={() => void preview(item)}>{quoteBusy === item.id ? "محاسبه..." : "محاسبه"}</button></div>{quotes[item.id] && <small className="table-subtitle">{quotes[item.id].isEligible ? `نسخه ${quotes[item.id].revision} · از ${quotes[item.id].tierFrom} واحد · ${quotes[item.id].quantity} × ${quotes[item.id].unitPrice?.toLocaleString("fa-IR")} = ${quotes[item.id].total?.toLocaleString("fa-IR")} ${quotes[item.id].currencyCode === "IRT" ? "تومان" : "ریال"}` : quotes[item.id].reason}</small>}</td><td>{statuses[item.status] ?? item.status}</td></tr>)}</tbody>
      </table>{loading ? <div className="empty-state">در حال دریافت...</div> : !error && !items.length ? <div className="empty-state">محصولی پیدا نشد.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setSelected(undefined); setPage(next); }}/>}
    </section>
    <p><Link className="text-link" href="/products/catalog">رفتن به فهرست محصولات برای ویرایش</Link></p>
  </main>;
}
