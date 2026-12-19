"use client";

import { useEffect, useId, useRef, useState } from "react";
import { ChevronDown, X } from "lucide-react";
import { apiFetch } from "@/lib/api";

type Item = { id: string; name: string; parentName?: string | null; baseUrl?: string };
type Props = { kind: "segment" | "source" | "category" | "source-category"; sourceId?: string; value: string; label: string; onChange: (id: string, label: string) => void };

export function SearchableFilterSelect({ kind, sourceId, value, label, onChange }: Props) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState("");
  const [page, setPage] = useState(1);
  const [items, setItems] = useState<Item[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState("");
  const root = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const title = kind === "segment" ? "گروه هدف" : kind === "source" ? "منبع" : "دسته‌بندی";

  useEffect(() => {
    if (!open || (kind === "source-category" && !sourceId)) return;
    const close = (event: PointerEvent) => { if (!root.current?.contains(event.target as Node)) setOpen(false); };
    document.addEventListener("pointerdown", close);
    return () => document.removeEventListener("pointerdown", close);
  }, [open, kind, sourceId]);

  useEffect(() => {
    if (!open || (kind === "source-category" && !sourceId)) return;
    const controller = new AbortController();
    const timer = setTimeout(async () => {
      setLoading(true); setError(""); setItems([]);
      try {
        const params = new URLSearchParams({ page: String(page), pageSize: "10", search: query.trim() });
        const endpoint = kind === "segment" ? "/api/v1/customer-segments" : kind === "category" ? "/api/v1/business-categories" : kind === "source-category" ? "/api/v1/source-advertisements/categories" : "/api/v1/lists/sources";
        if (kind === "source-category" && sourceId) params.set("sourceId", sourceId);
        const response = await apiFetch(`${endpoint}?${params}`, { signal: controller.signal });
        if (!response.ok) throw new Error();
        const data: { items: Item[]; total?: number; totalCount?: number } = await response.json();
        if (!controller.signal.aborted) { setItems(data.items); setTotal(data.total ?? data.totalCount ?? 0); }
      } catch { if (!controller.signal.aborted) setError(`دریافت ${title} ممکن نشد.`); }
      finally { if (!controller.signal.aborted) setLoading(false); }
    }, 250);
    return () => { controller.abort(); clearTimeout(timer); };
  }, [open, page, query, kind, title, sourceId]);

  function show() { setQuery(""); setPage(1); setOpen(true); }
  function choose(item: Item) { onChange(item.id, item.name); setOpen(false); input.current?.focus(); }
  return <div ref={root} className="relative">
    <div className="relative">
      <input ref={input} role="combobox" disabled={kind === "source-category" && !sourceId} aria-label={`جستجو و انتخاب ${title}`} aria-expanded={open} aria-controls={listId} aria-autocomplete="list" autoComplete="off" value={open ? query : label} placeholder={kind === "segment" ? "انتخاب گروه هدف" : kind === "source-category" && !sourceId ? "ابتدا منبع را انتخاب کنید" : `همه ${kind === "source" ? "منابع" : "دسته‌ها"}`} onFocus={() => { if (!open) show(); }} onClick={() => { if (!open) show(); }} onChange={event => { setOpen(true); setPage(1); setItems([]); setQuery(event.target.value); }} onKeyDown={event => { if (event.key === "Escape") { setOpen(false); input.current?.blur(); } else if (event.key === "ArrowDown") { event.preventDefault(); if (!open) show(); else root.current?.querySelector<HTMLButtonElement>('[role="option"]')?.focus(); } }} style={{ paddingLeft: 80 }}/>
      <div className="absolute left-2 top-1/2 flex -translate-y-1/2 items-center gap-1">
        {value && <button type="button" title={`پاک کردن ${title}`} aria-label={`پاک کردن ${title}`} className="rounded p-1 text-slate-500 hover:bg-slate-100" onClick={() => { onChange("", ""); setQuery(""); setPage(1); setOpen(false); }}><X size={15}/></button>}
        <button type="button" disabled={kind === "source-category" && !sourceId} title={`نمایش ${title}`} aria-label={`نمایش ${title}`} aria-expanded={open} className="rounded p-1 text-slate-500 hover:bg-slate-100" onMouseDown={event => event.preventDefault()} onClick={() => { if (open) setOpen(false); else { show(); input.current?.focus(); } }}><ChevronDown size={16}/></button>
      </div>
    </div>
    {open && <div className="absolute z-30 mt-1 w-full rounded-lg border border-slate-200 bg-white p-2 shadow-lg">
      {error && <p className="px-2 py-2 text-sm text-red-600" role="alert">{error}</p>}
      {loading && <p className="px-2 py-2 text-sm text-slate-500" role="status">در حال دریافت…</p>}
      <div id={listId} role="listbox" aria-label={`نتایج ${title}`} className="max-h-56 overflow-y-auto">
        {!loading && !error && items.map((item, index) => <button key={item.id} type="button" role="option" aria-selected={item.id === value} onClick={() => choose(item)} onKeyDown={event => { if (event.key === "Escape") { setOpen(false); input.current?.focus(); } else if (event.key === "ArrowDown" || event.key === "ArrowUp") { event.preventDefault(); const options = root.current?.querySelectorAll<HTMLButtonElement>('[role="option"]'); options?.[index + (event.key === "ArrowDown" ? 1 : -1)]?.focus(); } }} className="block w-full rounded px-3 py-2 text-right hover:bg-indigo-50 focus:bg-indigo-50"><span className="block">{item.name}</span>{(item.parentName || item.baseUrl) && <small className="block text-slate-500">{item.parentName ? `دسته پدر: ${item.parentName}` : item.baseUrl}</small>}</button>)}
      </div>
      {!loading && !error && !items.length && <p className="px-2 py-2 text-sm text-slate-500">موردی پیدا نشد.</p>}
      {!error && total > 10 && <nav aria-label={`صفحه‌بندی ${title}`} className="mt-1 flex items-center justify-between border-t border-slate-100 pt-2 text-xs"><button type="button" disabled={page <= 1 || loading} onClick={() => setPage(page - 1)} className="px-2 py-1 disabled:opacity-40">قبلی</button><span>صفحه {page.toLocaleString("fa-IR")} از {Math.ceil(total / 10).toLocaleString("fa-IR")}</span><button type="button" disabled={page * 10 >= total || loading} onClick={() => setPage(page + 1)} className="px-2 py-1 disabled:opacity-40">بعدی</button></nav>}
    </div>}
  </div>;
}
