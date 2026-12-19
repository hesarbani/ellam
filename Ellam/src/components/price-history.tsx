"use client";

import { useState, useEffect } from "react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Version = {
  revision: number; actorId: string; recordedAt: string; priceAmount: number | null;
  priceUnit: string; currencyCode: string | null; minimumOrderQuantity: number;
  priceValidFrom: string | null; priceValidTo: string | null; pricingRule: string;
  priceModel: string; tiers: { from: number; amount: number }[];
};

type History = { items: Version[]; editor: boolean; total: number };

export function PriceHistory({ item, onSaved, onClose }: {
  item: { id: string; name: string; updatedAt: string; status: string };
  onSaved: () => void; onClose: () => void;
}) {
  const [page, setPage] = useState(1);
  const [history, setHistory] = useState<History>();
  const [tiers, setTiers] = useState<{from: string; amount: string}[]>([]);
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const path = "/api/v1/products/" + item.id;
  const current = history?.items[0];

  useEffect(() => {
    const controller = new AbortController();
    async function read() {
      try {
        const response = await apiFetch(path + "/price-history?page=" + page, { signal: controller.signal });
        if (!response.ok) throw Error();
        const data: History = await response.json();
        if (controller.signal.aborted) return;
        setHistory(data);
        setTiers(data.items[0]?.tiers.map(t => ({ from: String(t.from), amount: String(t.amount) })) ?? []);
      } catch {
        if (!controller.signal.aborted) setError("دریافت تاریخچه ممکن نشد.");
      }
    }
    void read();
    return () => controller.abort();
  }, [path, page]);

  async function save() {
    setBusy(true);
    setError("");
    try {
      const response = await apiFetch(path + "/price-tiers", {
        method: "PUT", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ expectedUpdatedAt: item.updatedAt, revision: current?.revision, tiers }),
      });
      if (response.ok) onSaved();
      else setError((await response.json()).error ?? "ذخیره ممکن نشد. تعداد و نرخ‌ها را بررسی کنید.");
    } catch { setError("ذخیره انجام نشد. وضعیت اتصال و مجوز را بررسی کنید."); }
    finally { setBusy(false); }
  }

  return <section className="panel table-panel">
    <div className="panel-header"><h2>تاریخچه قیمت {item.name}</h2>
      <button className="button" disabled={busy} onClick={onClose}>بستن</button>
    </div>
    {error && <div role="alert" className="notice">{error}</div>}
    {!history && !error && <p role="status">دریافت تاریخچه…</p>}
    {page === 1 && history?.editor && current?.priceModel === "Fixed" && current.currencyCode &&
      current.priceAmount != null && ["Draft", "Active"].includes(item.status) &&
      <form className="notice" onSubmit={event => {event.preventDefault(); void save();}}>
        <p>نرخ پایه از {current.minimumOrderQuantity} {current.priceUnit} شروع می‌شود. آستانه‌ها را به ترتیب صعودی وارد کنید. نرخ آخرین آستانه‌ای که سفارش به آن رسیده برای تمام تعداد اعمال می‌شود.</p>
        {item.status === "Active" && <p>پس از تغییر نرخ، محصول برای بازبینی مجدد از حالت فعال خارج می‌شود.</p>}
        {tiers.map((t, i) => <div className="row-actions" key={i}>
          <label>از تعداد <input type="number" step="0.001" min="0.001" required value={t.from} disabled={busy}
            onChange={event => setTiers(tiers.map((x,j) => i === j ? {...x, from: event.target.value} : x))}/></label>
          <label>نرخ واحد ({current.currencyCode === "IRT" ? "تومان" : "ریال"}) <input type="number" step="0.01" min="0" required value={t.amount} disabled={busy}
            onChange={event => setTiers(tiers.map((x,j) => i === j ? {...x, amount: event.target.value} : x))}/></label>
          <button type="button" className="button" disabled={busy} onClick={() => setTiers(tiers.filter((_,j) => i !== j))}>حذف پلکان</button>
        </div>)}
        <div className="row-actions">
          <button className="button button-secondary" type="button" disabled={busy || tiers.length >= 50} onClick={() => setTiers([...tiers,{from:"", amount:""}])}>افزودن پلکان</button>
          <button className="button button-primary" disabled={busy}>{busy ? "در حال ثبت…" : "ثبت نرخ‌ها"}</button>
        </div>
      </form>}
    {history && <>
      <div className="table-wrap"><table><thead><tr><th>نسخه و عامل</th><th>نرخ پایه</th><th>آستانه و نرخ واحد</th><th>اعتبار</th><th>شرایط</th></tr></thead>
        <tbody>{history.items.map(v => <tr key={v.revision}>
          <td>{v.revision} · {new Date(v.recordedAt).toLocaleString("fa-IR")}<small className="table-subtitle">{v.actorId === "migration" ? "انتقال سوابق" : v.actorId}</small></td>
          <td>{v.priceModel === "Negotiated" ? "توافقی" : (v.priceAmount?.toLocaleString("fa-IR") ?? "نامشخص") + " " + (v.currencyCode ?? "ارز نامشخص")}<small className="table-subtitle">از {v.minimumOrderQuantity} {v.priceUnit}</small></td>
          <td>{v.tiers.map(t => <div key={t.from}>از {t.from} تا آستانه بعدی، {t.amount.toLocaleString("fa-IR")}</div>)}{!v.tiers.length && "—"}</td>
          <td>{v.priceValidFrom ?? "بدون شروع"} تا {v.priceValidTo ?? "بدون پایان"}</td>
          <td>{v.pricingRule || "—"}</td>
        </tr>)}</tbody>
      </table></div>
      {history.total > 10 && <Pagination page={page} total={history.total} pageSize={10} onPageChange={n => {setError(""); setHistory(undefined); setPage(n);}}/>}
      {!history.total && <p>هنوز نسخه‌ای ثبت نشده است.</p>}
    </>}
  </section>;
}
