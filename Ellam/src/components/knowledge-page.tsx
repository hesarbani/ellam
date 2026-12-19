"use client";
import { KnowledgeRetrieval } from "./knowledge-retrieval";

import { useEffect, useState } from "react";
import Link from "next/link";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";
import { ProductKnowledgeDialog } from "@/components/product-knowledge-dialog";
import { KnowledgeDocuments } from "@/components/knowledge-documents";
import { KnowledgeFiles } from "@/components/knowledge-files";

type Product = { id: string; name: string; kind: string };
type ProductList = { items: Product[]; total: number; pageSize: number };
type Field = { key: string; label: string; question: string; value: string | null; status: string; updatedAt: string | null };
type Knowledge = { fields: Field[] };
const kinds: Record<string, string> = { Physical: "کالای فیزیکی", Digital: "محصول دیجیتال", Service: "خدمت" };

export function KnowledgePage() {
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Product[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState("");
  const [selected, setSelected] = useState<Product | null>(null);
  const [knowledge, setKnowledge] = useState<Knowledge | null>(null);
  const [detailError, setDetailError] = useState("");
  const [detailLoading, setDetailLoading] = useState(false);
  const [editing, setEditing] = useState(false);
  const [revision, setRevision] = useState(0);
  const [documentsRevision, setDocumentsRevision] = useState(0);

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(async () => {
      setLoading(true); setError("");
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "20", search: query.trim() });
        const response = await apiFetch(`/api/v1/lists/products?${params}`, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 401 ? "برای مشاهده اطلاعات ابتدا وارد حساب شوید." : "دریافت محصولات ممکن نشد.");
        const result: ProductList = await response.json();
        if (controller.signal.aborted) return;
        const last = Math.max(1, Math.ceil(result.total / result.pageSize));
        if (page > last) { setPage(last); return; }
        setItems(result.items); setTotal(result.total);
      } catch (exception) { if (!controller.signal.aborted) { setItems([]); setError(exception instanceof Error ? exception.message : "اتصال به سرور برقرار نشد."); } }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }, 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [page, query]);

  useEffect(() => {
    if (!selected) return;
    const controller = new AbortController();
    async function load() {
      setDetailLoading(true); setDetailError(""); setKnowledge(null);
      try {
        const response = await apiFetch(`/api/v1/products/${selected!.id}/knowledge`, { signal: controller.signal });
        if (!response.ok) throw new Error(response.status === 401 ? "نشست شما منقضی شده است؛ دوباره وارد شوید." : "دریافت دانش محصول ممکن نشد.");
        const data: Knowledge = await response.json();
        if (!controller.signal.aborted) setKnowledge(data);
      } catch (exception) { if (!controller.signal.aborted) setDetailError(exception instanceof Error ? exception.message : "اتصال به سرور برقرار نشد."); }
      finally { if (!controller.signal.aborted) setDetailLoading(false); }
    }
    void load();
    return () => controller.abort();
  }, [selected, revision]);

  const confirmed = knowledge?.fields.filter((field) => field.status === "Confirmed" && field.value?.trim()) ?? [];
  const pending = knowledge?.fields.filter((field) => field.status !== "Confirmed").length ?? 0;

  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / محصولات / پایگاه دانش</div>
    <div className="page-heading"><div><h1>پایگاه دانش محصولات</h1><p>پرونده هر محصول از پاسخ‌هایی ساخته می‌شود که برای همان محصول ثبت و تأیید کرده‌اید.</p></div></div>
    {error && <div className="notice" role="alert">{error}</div>}
    <section className="panel table-panel">
      <div className="panel-header"><h2>انتخاب محصول</h2><label className="search-box"><span className="sr-only">جستجوی محصول</span><input maxLength={150} value={query} onChange={(event) => { setQuery(event.target.value); setPage(1); setItems([]); setLoading(true); }} placeholder="جستجوی محصول"/></label></div>
      <div className="table-wrap"><table><thead><tr><th>محصول</th><th>نوع</th><th>پرونده دانش</th></tr></thead><tbody>{!loading && !error && items.map((item) => <tr key={item.id}><td>{item.name}</td><td>{kinds[item.kind] ?? item.kind}</td><td><button type="button" className="button button-secondary knowledge-action" onClick={() => setSelected(item)}>مشاهده پرونده</button></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت محصولات...</div> : !error && !items.length ? <div className="empty-state">محصولی پیدا نشد.</div> : null}</div>
      {!loading && !error && <Pagination page={page} pageSize={20} total={total} onPageChange={(next) => { setItems([]); setLoading(true); setPage(next); }}/>}
    </section>
    {selected && <section className="panel" style={{ padding: 24, marginTop: 20 }} aria-label={`پرونده دانش ${selected.name}`}>
      <div className="panel-header"><div><h2>پرونده دانش: {selected.name}</h2><p>فقط پاسخ‌های تأییدشده در این پرونده نمایش داده می‌شوند.</p></div><div className="row-actions"><button type="button" className="button button-primary" disabled={detailLoading} onClick={() => setEditing(true)}>ویرایش پاسخ‌ها و سؤال‌ها</button><button type="button" className="button button-secondary" onClick={() => setSelected(null)}>بستن پرونده</button></div></div>
      {detailLoading ? <div className="empty-state">در حال دریافت پرونده...</div> : detailError ? <div className="notice" role="alert">{detailError} <button type="button" className="button button-secondary" onClick={() => setRevision((current) => current + 1)}>تلاش دوباره</button></div> : <>
        <p>{confirmed.length.toLocaleString("fa-IR")} پاسخ تأییدشده · {pending.toLocaleString("fa-IR")} سؤال بدون پاسخ تأییدشده</p>
        {confirmed.length ? <div className="knowledge-dossier">{confirmed.map((field) => <article className="knowledge-entry" key={field.key}><h3>{field.key.startsWith("ai_") ? field.question : field.label}</h3>{!field.key.startsWith("ai_") && <p>{field.question}</p>}<div className="knowledge-answer">{field.value}</div>{field.updatedAt && <small>آخرین ثبت: {new Date(field.updatedAt).toLocaleString("fa-IR")}</small>}</article>)}</div> : <div className="empty-state">هنوز پاسخی برای این محصول تأیید نشده است. برای افزودن اطلاعات، «ویرایش پاسخ‌ها و سؤال‌ها» را انتخاب کنید.</div>}
      </>}
      <KnowledgeRetrieval key={selected.id} productId={selected.id}/>
      <KnowledgeDocuments key={`${selected.id}-${documentsRevision}`} productId={selected.id}/>
      <KnowledgeFiles key={selected.id} productId={selected.id} onDraftCreated={() => setDocumentsRevision(current => current + 1)}/>
    </section>}
    {selected && editing && <ProductKnowledgeDialog productId={selected.id} productName={selected.name} onClose={() => { setEditing(false); setRevision((current) => current + 1); }}/>}
  </main>;
}
