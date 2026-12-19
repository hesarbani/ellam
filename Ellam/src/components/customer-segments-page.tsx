"use client";
import { audienceLabel } from "@/config/navigation";
import {MemberChannels} from "./member-channels";

import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import Link from "next/link";
import { Check, ChevronDown, ChevronLeft, X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "@/components/pagination";

type Segment = { id: string; name: string; description: string; productId?: string | null; categoryId?: string | null; categoryIds?: string[]; province: string; city: string; provinces?: string[]; cities?: string[]; partyType: string; status: string; revision: number };
type Product = { id: string; name: string; status: string };
type Reference = { id: string; name: string; parentId?: string | null; parentName?: string | null; path: string; depth: number };
type CategoryNode = { id: string; name: string; parentId: string | null; children?: CategoryNode[] };
type CategoryTreeItem = Reference & { children: CategoryTreeItem[] };
type GeoOption = { id: string; province: string; city: string };
type Organization = { id: string; name: string; category: string; city: string; province?: string; partyType?: string; businessPhone: string; sourceUrl: string; sourceObservedAt?: string };
type Page<T> = { items: T[]; total: number };
type SegmentForm = { name: string; description: string; productId: string; productName: string; categoryIds: string[]; provinces: string[]; cities: string[]; partyType: string };
const empty: SegmentForm = { name: "", description: "", productId: "", productName: "", categoryIds: [], provinces: [], cities: [], partyType: "" };
const tabs = ["مشخصات گروه", "دسته‌های کسب‌وکار", "استان و شهر"];

async function loadBusinessCategories(signal: AbortSignal): Promise<Reference[]> {
  const treeResponse = await apiFetch("/api/v1/business-categories/tree", { signal });
  if (treeResponse.ok) {
    const tree: CategoryNode[] = await treeResponse.json();
    const flattened: Reference[] = [];
    const visit = (nodes: CategoryNode[], parentPath = "", parentName: string | null = null, depth = 0) => {
      for (const node of nodes) {
        const path = parentPath ? `${parentPath} / ${node.name}` : node.name;
        flattened.push({ id: node.id, name: node.name, parentName, path, depth });
        if (node.children?.length) visit(node.children, path, node.name, depth + 1);
      }
    };
    visit(tree);
    return flattened;
  }
  if (treeResponse.status !== 422) throw new Error("دریافت درخت دسته‌بندی‌ها ممکن نشد.");

  const pageSize = 100;
  const firstResponse = await apiFetch(`/api/v1/business-categories?page=1&pageSize=${pageSize}`, { signal });
  if (!firstResponse.ok) throw new Error("دریافت دسته‌بندی‌ها ممکن نشد.");
  const first: { items: Omit<Reference, "path" | "depth">[]; totalCount: number } = await firstResponse.json();
  const pages = Math.ceil(first.totalCount / pageSize);
  const rest = await Promise.all(Array.from({ length: Math.max(0, pages - 1) }, async (_, index) => {
    const response = await apiFetch(`/api/v1/business-categories?page=${index + 2}&pageSize=${pageSize}`, { signal });
    if (!response.ok) throw new Error("دریافت همهٔ دسته‌بندی‌ها ممکن نشد.");
    return (await response.json() as { items: Omit<Reference, "path" | "depth">[] }).items;
  }));
  const rows = [...first.items, ...rest.flat()];
  const byId = new Map(rows.map(item => [item.id, item]));
  const pathFor = (item: Omit<Reference, "path" | "depth">, visited = new Set<string>()): { path: string; depth: number } => {
    if (!item.parentId || visited.has(item.id)) return { path: item.name, depth: 0 };
    const parent = byId.get(item.parentId);
    if (!parent) return { path: item.name, depth: 0 };
    visited.add(item.id);
    const parentPath = pathFor(parent, visited);
    return { path: `${parentPath.path} / ${item.name}`, depth: parentPath.depth + 1 };
  };
  return rows.map(item => ({ ...item, ...pathFor(item) }));
}

function LocationPicker({ geography, provinces, cities, onChange }: {
  geography: GeoOption[];
  provinces: string[];
  cities: string[];
  onChange: (provinces: string[], cities: string[]) => void;
}) {
  const [query, setQuery] = useState("");
  const [expanded, setExpanded] = useState(() => new Set(provinces));
  const [collapsedMatches, setCollapsedMatches] = useState<string[]>([]);
  const tree = useMemo(() => {
    const groups = new Map(geography.filter(row => !row.city).map(row => [row.province, new Set<string>()]));
    for (const { province, city } of geography) if (city) groups.get(province)?.add(city);
    const sort = (a: string, b: string) => a.localeCompare(b, "fa");
    return [...groups.keys()].sort(sort).map(province => ({
      province, children: [...groups.get(province)!].sort(sort),
    }));
  }, [geography]);
  const normalize = (text: string) => text.replace(/ي/g, "ی").replace(/ك/g, "ک").replace(/[\s\u200c]/g, "");
  const search = normalize(query);
  const visible = tree.flatMap(({ province, children }) => {
    if (normalize(province).includes(search)) return [{ province, children }];
    const matches = children.filter(city => normalize(city).includes(search));
    return matches.length ? [{ province, children: matches }] : [];
  });
  function toggleBranch(province: string, open: boolean) {
    if (search) {
      setCollapsedMatches(open ? [...collapsedMatches, province] : collapsedMatches.filter(p => p !== province));
      return;
    }
    const next = new Set(expanded);
    if (open) next.delete(province);
    else next.add(province);
    setExpanded(next);
  }
  function toggleProvince(province: string) {
    if (!provinces.includes(province)) {
      setExpanded(new Set([...expanded, province]));
      onChange([...provinces, province], cities);
      return;
    }
    const remaining = provinces.filter(p => p !== province);
    const allowed = new Set(tree.filter(row => remaining.includes(row.province)).flatMap(row => row.children));
    onChange(remaining, cities.filter(city => allowed.has(city)));
  }
  function toggleCity(province: string, city: string) {
    const parents = provinces.includes(province) ? provinces : [...provinces, province];
    setExpanded(new Set([...expanded, province]));
    onChange(parents, provinces.includes(province) && cities.includes(city)
      ? cities.filter(c => c !== city) : [...new Set([...cities, city])]);
  }
  return <div className="segment-category-picker-control">
    <label className="form-field">جستجو در استان‌ها و شهرها
      <input type="search" value={query} onChange={event => { setQuery(event.target.value); setCollapsedMatches([]); }} placeholder="نام استان یا شهر را جستجو کنید" />
    </label>
    <ul className="segment-category-tree segment-location-tree" aria-label="درخت استان‌ها و شهرها">
      {visible.map(({ province, children }) => {
        const open = search ? !collapsedMatches.includes(province) : expanded.has(province);
        const selected = provinces.includes(province);
        return <li key={province}>
          <div className="segment-category-tree-row">
            {children.length ? <button type="button" className="segment-category-expander" aria-expanded={open}
              aria-label={`${open ? "بستن" : "بازکردن"} شهرهای ${province}`} onClick={() => toggleBranch(province, open)}>
              {open ? <ChevronDown size={16}/> : <ChevronLeft size={16}/>}
            </button> : <span className="segment-category-expander-spacer"/>}
            <label className="segment-category-checkbox">
              <input type="checkbox" aria-label={`استان ${province}`} checked={selected} onChange={() => toggleProvince(province)}/>
              <strong>{province}</strong>
            </label>
          </div>
          {open && children.length > 0 && <ul aria-label={`شهرهای ${province}`}>
            {children.map(city => <li key={city}>
              <div className="segment-category-tree-row">
                <span className="segment-category-expander-spacer"/>
                <label className="segment-category-checkbox">
                  <input type="checkbox" aria-label={`شهر ${city}، استان ${province}`} checked={selected && cities.includes(city)} onChange={() => toggleCity(province, city)}/>
                  <strong>{city}</strong>
                </label>
              </div>
            </li>)}
          </ul>}
        </li>;
      })}
      {!visible.length && <li className="empty-state">استان یا شهری پیدا نشد.</li>}
    </ul>
    {provinces.length > 0 && <div className="segment-category-selected" aria-label="محدوده‌های انتخاب‌شده">
      {provinces.map(p => <button key={p} type="button" onClick={() => toggleProvince(p)}>استان {p}<X size={14}/></button>)}
      {cities.map(city => <button key={city} type="button" onClick={() => onChange(provinces, cities.filter(c => c !== city))}>شهر {city}<X size={14}/></button>)}
    </div>}
  </div>;
}

function CategoryMultiPicker({ categories, selectedIds, onChange }: { categories: Reference[]; selectedIds: string[]; onChange: (ids: string[]) => void }) {
  const [query, setQuery] = useState("");
  const [expanded, setExpanded] = useState<Set<string> | null>(null);
  const tree = useMemo(() => {
    const nodes = new Map(categories.map(item => [item.id, { ...item, children: [] as CategoryTreeItem[] }]));
    const roots: CategoryTreeItem[] = [];
    for (const item of categories) {
      const node = nodes.get(item.id)!;
      const parent = item.parentId ? nodes.get(item.parentId) : undefined;
      if (parent) parent.children.push(node);
      else roots.push(node);
    }
    const sort = (items: CategoryTreeItem[]) => { items.sort((a, b) => a.name.localeCompare(b.name, "fa")); items.forEach(item => sort(item.children)); };
    sort(roots);
    return roots;
  }, [categories]);
  const visible = useMemo(() => {
    const term = query.trim();
    if (!term) return tree;
    const filter = (items: CategoryTreeItem[]): CategoryTreeItem[] => items.flatMap(item => {
      const children = filter(item.children);
      return item.path.includes(term) || children.length ? [{ ...item, children }] : [];
    });
    return filter(tree);
  }, [query, tree]);
  function toggle(id: string) { onChange(selectedIds.includes(id) ? selectedIds.filter(value => value !== id) : [...selectedIds, id]); }
  function toggleExpanded(id: string) { setExpanded(current => { const next = new Set(current ?? categories.filter(item => item.depth === 0).map(item => item.id)); if (next.has(id)) next.delete(id); else next.add(id); return next; }); }
  function renderNodes(nodes: CategoryTreeItem[], depth = 0): ReactNode {
    return nodes.map(item => {
      const isExpanded = Boolean(query.trim()) || (expanded === null ? depth === 0 : expanded.has(item.id));
      return <li role="treeitem" aria-selected={selectedIds.includes(item.id)} aria-expanded={item.children.length ? isExpanded : undefined} key={item.id}>
        <div className="segment-category-tree-row" style={{ paddingRight: 8 + Math.min(depth, 8) * 18 }}>
          {item.children.length ? <button type="button" className="segment-category-expander" aria-label={`${isExpanded ? "بستن" : "بازکردن"} زیرگروه‌های ${item.name}`} aria-expanded={isExpanded} onClick={() => toggleExpanded(item.id)}>{isExpanded ? <ChevronDown size={16}/> : <ChevronLeft size={16}/>}</button> : <span className="segment-category-expander-spacer"/>}
          <label className="segment-category-checkbox"><input type="checkbox" checked={selectedIds.includes(item.id)} onChange={() => toggle(item.id)}/><span><strong>{item.name}</strong>{depth > 0 && <small>{item.parentName}</small>}</span></label>
        </div>
        {item.children.length > 0 && isExpanded && <ul role="group">{renderNodes(item.children, depth + 1)}</ul>}
      </li>;
    });
  }
  return <div className="segment-category-picker-control">
    <label className="form-field">جستجو در دسته‌بندی‌های کسب‌وکار<input value={query} onChange={event => setQuery(event.target.value)} placeholder="نام دسته یا زیر‌دسته را جستجو کنید" /></label>
    <ul className="segment-category-tree" role="tree" aria-label="درخت دسته‌بندی کسب‌وکارها">{renderNodes(visible)}</ul>
    {!visible.length && <div className="empty-state">دسته‌ای با این نام پیدا نشد.</div>}
    {selectedIds.length > 0 && <div className="segment-category-selected" aria-label="دسته‌های انتخاب‌شده">{selectedIds.map(id => {
      const item = categories.find(category => category.id === id);
      return item ? <button type="button" className="button button-secondary" key={id} onClick={() => toggle(id)} title="حذف این دسته">{item.path} ×</button> : null;
    })}</div>}
  </div>;
}

export function CustomerSegmentsPage() {
  const dialog = useRef<HTMLDialogElement>(null);
  const membersDialog = useRef<HTMLDialogElement>(null);
  const [items, setItems] = useState<Segment[]>([]); const [total, setTotal] = useState(0); const [page, setPage] = useState(1);
  const [products, setProducts] = useState<Product[]>([]); const [categories, setCategories] = useState<Reference[]>([]); const [geography, setGeography] = useState<GeoOption[]>([]);
  const [selected, setSelected] = useState<Segment | null>(null); const [matches, setMatches] = useState<Organization[]>([]); const [matchTotal, setMatchTotal] = useState(0); const [matchPage, setMatchPage] = useState(1);
  const [matchesLoading, setMatchesLoading] = useState(false); const [matchesError, setMatchesError] = useState("");
  const [form, setForm] = useState<SegmentForm>(empty); const [editing, setEditing] = useState<Segment | "new" | null>(null); const [tab, setTab] = useState(0); const [search, setSearch] = useState("");
  const [loading, setLoading] = useState(true); const [busy, setBusy] = useState(false); const [error, setError] = useState(""); const [canArchive, setCanArchive] = useState(false);
  const load = useCallback(async (signal?: AbortSignal) => {
    setLoading(true); setError("");
    try { const params = new URLSearchParams({ page: String(page), pageSize: "20", search: search.trim() }); const response = await apiFetch(`/api/v1/customer-segments/?${params}`, { signal }); if (!response.ok) throw new Error(); const result: Page<Segment> = await response.json(); if (signal?.aborted) return; const last = Math.max(1, Math.ceil(result.total / 20)); if (page > last) { setPage(last); return; } setItems(result.items); setTotal(result.total); }
    catch { if (!signal?.aborted) setError("دریافت گروه‌های هدف ممکن نشد؛ اتصال API و پایگاه داده را بررسی کنید."); }
    finally { if (!signal?.aborted) setLoading(false); }
  }, [page, search]);
  useEffect(() => { const controller = new AbortController(); const timer = window.setTimeout(() => void load(controller.signal), 0); return () => { window.clearTimeout(timer); controller.abort(); }; }, [load]);
  useEffect(() => { const controller = new AbortController(); apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async response => { if (!response.ok) return; const user: { roles: string[] } = await response.json(); if (!controller.signal.aborted) setCanArchive(user.roles.includes("Owner") || user.roles.includes("Admin")); }).catch(() => {}); return () => controller.abort(); }, []);
  useEffect(() => { const controller = new AbortController(); Promise.all([apiFetch("/api/v1/products/", { signal: controller.signal }), loadBusinessCategories(controller.signal), apiFetch("/api/v1/customer-segments/options", { signal: controller.signal })]).then(async ([p, categoriesResult, g]) => { if (!p.ok || !g.ok) throw new Error(); const [productsResult, geographyResult]: [Product[], GeoOption[]] = await Promise.all([p.json(), g.json()]); if (!controller.signal.aborted) { setProducts(productsResult); setCategories(categoriesResult); setGeography(geographyResult); } }).catch(() => { if (!controller.signal.aborted) setError("دریافت محصول، دسته یا فهرست استان و شهر ممکن نشد."); }); return () => controller.abort(); }, []);
  useEffect(() => { const node = membersDialog.current; if (selected && node && !node.open) node.showModal(); else if (!selected && node?.open) node.close(); return () => { if (node?.open) node.close(); }; }, [selected]);
  useEffect(() => { if (!selected) return; const controller = new AbortController(); const params = new URLSearchParams({ page: String(matchPage), pageSize: "10" }); apiFetch(`/api/v1/customer-segments/${selected.id}/organizations?${params}`, { signal: controller.signal }).then(async response => { if (!response.ok) throw new Error(); const result: Page<Organization> = await response.json(); if (!controller.signal.aborted) { setMatches(result.items); setMatchTotal(result.total); } }).catch(() => { if (!controller.signal.aborted) setMatchesError("دریافت اعضای گروه انجام نشد؛ اتصال API را بررسی کنید."); }).finally(() => { if (!controller.signal.aborted) setMatchesLoading(false); }); return () => controller.abort(); }, [selected, matchPage]);
  useEffect(() => { const node = dialog.current; if (editing && node && !node.open) node.showModal(); else if (!editing && node?.open) node.close(); return () => { if (node?.open) node.close(); }; }, [editing]);
  function navigateStep(event: React.MouseEvent<HTMLButtonElement>, next: number) {
    // Wizard navigation must never be interpreted as a form submission or a dialog action.
    event.preventDefault();
    event.stopPropagation();
    setTab(Math.max(0, Math.min(tabs.length - 1, next)));
    const node = dialog.current;
    if (editing && node && !node.open) node.showModal();
  }
  function begin(item: Segment | "new") {
    setError(""); setTab(0); setEditing(item);
    if (item === "new") setForm(empty);
    else { setForm({ name: item.name, description: item.description, productId: item.productId ?? "", productName: products.find(p => p.id === item.productId)?.name ?? "", categoryIds: item.categoryIds ?? (item.categoryId ? [item.categoryId] : []), provinces: item.provinces ?? (item.province ? [item.province] : []), cities: item.cities ?? (item.city ? [item.city] : []), partyType: item.partyType }); }
  }
  async function save(event: React.FormEvent<HTMLFormElement>) {
    event.preventDefault(); if (!editing || busy) return;
    const exactProduct = form.productName ? products.find(p => p.name === form.productName) : products.find(p => p.id === form.productId);
    if ((form.productName || form.productId) && !exactProduct) { setError("فهرست محصول هنوز بارگیری نشده یا محصول دیگر موجود نیست؛ دوباره انتخاب کنید."); setTab(0); return; }
    if (form.cities.length && !form.provinces.length) { setError("برای انتخاب شهر، ابتدا حداقل یک استان انتخاب کنید."); setTab(2); return; }
    setBusy(true); setError("");
    try {
      const isNew = editing === "new";
      const response = await apiFetch(`/api/v1/customer-segments/${isNew ? "" : editing.id}`, { method: isNew ? "POST" : "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ name: form.name, description: form.description, productId: exactProduct?.id ?? null, categoryIds: form.categoryIds, provinces: form.provinces, cities: form.cities, partyType: form.partyType, revision: isNew ? null : editing.revision }) });
      if (!response.ok) { const result = await response.json().catch(() => null) as { error?: string } | null; throw new Error(result?.error ?? (response.status === 409 ? "این گروه هم‌زمان تغییر کرده؛ دوباره بارگذاری کنید." : "ثبت گروه هدف انجام نشد.")); }
      setEditing(null); await load();
    } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال سرور برقرار نشد."); }
    finally { setBusy(false); }
  }
  async function archive(item: Segment) { if (busy || !window.confirm(`بخش «${item.name}» بایگانی شود؟`)) return; setBusy(true); setError(""); try { const response = await apiFetch(`/api/v1/customer-segments/${item.id}/archive?revision=${item.revision}`, { method: "POST" }); if (!response.ok) throw new Error(response.status === 409 ? "بخش هم‌زمان تغییر کرده است." : "بایگانی بخش انجام نشد."); await load(); } catch (reason) { setError(reason instanceof Error ? reason.message : "اتصال سرور برقرار نشد."); } finally { setBusy(false); } }
  const selectedProduct = products.find(p => p.id === form.productId);
  function updateForm<K extends keyof SegmentForm>(key: K, value: SegmentForm[K]) { setForm(current => ({ ...current, [key]: value })); }

  return <main className="page-content"><div className="breadcrumbs"><Link href="/">پیشخوان</Link> / {audienceLabel} / گروه‌های هدف</div>
    <div className="page-heading"><div><h1>گروه‌های هدف</h1><p>گروه‌های هدف را با محصول، چند دسته کسب‌وکار و محدوده جغرافیایی تعریف کنید؛ اعضا از بانک کسب‌وکارهای ثبت‌شده محاسبه می‌شوند.</p></div><button type="button" className="button button-primary" onClick={() => begin("new")}>گروه جدید</button></div>
    <div className="notice"><div><strong>تطبیق زنده با بانک کسب‌وکار</strong><p>ذخیرهٔ گروه، دادهٔ تازه‌ای از وب جمع‌آوری نمی‌کند و برای افراد مجوز تماس ایجاد نمی‌کند. برای جستجو از منابع تأییدشده و برنامهٔ خزش استفاده کنید.</p></div></div>
    {error && !editing && <p className="form-error" role="alert">{error}</p>}
    <section className="panel table-panel"><div className="panel-header"><div><h2>فهرست گروه‌ها</h2><p>{total.toLocaleString("fa-IR")} مورد</p></div><input aria-label="جستجو در گروه‌ها" maxLength={150} value={search} placeholder="جستجوی گروه..." onChange={event => { setPage(1); setSearch(event.target.value); }}/></div><div className="table-wrap segment-list"><table><thead><tr><th>نام گروه</th><th>محدوده</th><th>دسته‌های کسب‌وکار</th><th>وضعیت</th><th>عملیات</th></tr></thead><tbody>{!loading && items.map(item => <tr key={item.id}><td>{item.name}</td><td data-label="محدوده">{[...(item.provinces ?? (item.province ? [item.province] : [])), ...(item.cities ?? (item.city ? [item.city] : []))].join("، ") || "همه مناطق"}</td><td data-label="دسته‌های کسب‌وکار">{(item.categoryIds ?? (item.categoryId ? [item.categoryId] : [])).map(id => categories.find(category => category.id === id)?.name).filter(Boolean).join("، ") || "همه دسته‌ها"}</td><td>{item.status === "Active" ? "فعال" : "بایگانی‌شده"}</td><td><div className="row-actions"><button type="button" className="button button-secondary knowledge-action" onClick={() => { setError(""); setMatches([]); setMatchTotal(0); setMatchesLoading(true); setMatchesError(""); setMatchPage(1); setSelected(item); }}>اعضا</button>{item.status === "Active" && <><button type="button" className="button button-secondary knowledge-action" onClick={() => begin(item)}>ویرایش</button>{canArchive && <button type="button" className="button button-secondary knowledge-action" disabled={busy} onClick={() => void archive(item)}>بایگانی</button>}</>}</div></td></tr>)}</tbody></table>{loading ? <div className="empty-state">در حال دریافت...</div> : !items.length && !error ? <div className="empty-state">گروه هدفی ثبت نشده است.</div> : null}</div>{!loading && <Pagination page={page} pageSize={20} total={total} onPageChange={setPage}/>}</section>
    <dialog ref={membersDialog} className="record-dialog segment-members-dialog" style={{ width: "min(1100px, calc(100% - 32px))" }} aria-labelledby="segment-members-title" onCancel={event => { event.preventDefault(); setSelected(null); }}>
      {selected && <><div className="dialog-header"><div><h2 id="segment-members-title">اعضای گروه: {selected.name}</h2><p>{matchesLoading && matchPage === 1 ? "در حال محاسبه و دریافت اعضا..." : `${matchTotal.toLocaleString("fa-IR")} کسب‌وکار منطبق با معیارهای این گروه`}</p></div><button type="button" className="icon-button" onClick={() => setSelected(null)} aria-label="بستن فهرست اعضا"><X size={20}/></button></div><div className="table-wrap" style={{ margin: 20, maxHeight: "55vh", overflow: "auto" }}><table><thead><tr><th>کسب‌وکار</th><th>دسته</th><th>شهر</th><th>تلفن</th><th>منبع</th><th>کانال‌های مخاطبان</th></tr></thead><tbody>{matches.map(item => <tr key={item.id}><td>{item.name}</td><td>{item.category || "—"}</td><td>{[item.province, item.city].filter(Boolean).join("، ") || "—"}</td><td dir="ltr">{item.businessPhone || "—"}</td><td><a href={item.sourceUrl} target="_blank" rel="noreferrer">مشاهده منبع</a></td><td><MemberChannels id={item.id}/></td></tr>)}</tbody></table>{matchesLoading && <div className="empty-state">در حال دریافت...</div>}{matchesError && <div className="empty-state" role="alert">{matchesError}</div>}{!matchesLoading && !matchesError && !matches.length && <div className="empty-state">عضوی با این معیارها پیدا نشد.</div>}</div><div className="dialog-actions"><span style={{ marginInlineEnd: "auto", color: "#8992a4", fontSize: 12 }}>{matchTotal.toLocaleString("fa-IR")} عضو · صفحه {matchPage.toLocaleString("fa-IR")}</span><Pagination page={matchPage} pageSize={10} total={matchTotal} onPageChange={next=>{setMatchesLoading(true); setMatchesError(""); setMatches([]); setMatchPage(next);}}/></div></>}
    </dialog>
    <dialog ref={dialog} className="record-dialog" aria-labelledby="segment-dialog-title" onCancel={event => { event.preventDefault(); if (!busy) setEditing(null); }}>
      {editing && <form onSubmit={event => void save(event)}><div className="dialog-header"><div><h2 id="segment-dialog-title">{editing === "new" ? "ساخت گروه هدف" : "ویرایش گروه هدف"}</h2><p>معیارهای گروه هدف را تعریف کنید؛ ذخیرهٔ این فرم پیام ارسال نمی‌کند و خزش را اجرا نمی‌کند.</p></div><button type="button" className="icon-button" disabled={busy} onClick={() => setEditing(null)} aria-label="بستن"><X size={20}/></button></div>
        <div className="segment-stepper" role="tablist" aria-label="مراحل ساخت گروه هدف" dir="rtl">{tabs.map((label, index) => <Fragment key={label}><button type="button" role="tab" aria-selected={tab === index} aria-current={tab === index ? "step" : undefined} className={`segment-step${index < tab ? " is-complete" : index === tab ? " is-active" : ""}`} onClick={event => navigateStep(event, index)}><span className="segment-step-marker">{index < tab ? <Check size={17} strokeWidth={3}/> : index + 1}</span><span className="segment-step-label">{label}</span></button>{index < tabs.length - 1 && <span aria-hidden="true" className={`segment-step-connector${index < tab ? " is-complete" : ""}`}/>}</Fragment>)}</div>
        <fieldset className="record-fieldset" disabled={busy}>
          {tab === 0 && <div className="dialog-fields"><label className="form-field">نام گروه<input required maxLength={150} value={form.name} onChange={event => updateForm("name", event.target.value)}/></label><label className="form-field">توضیحات<textarea maxLength={1000} value={form.description} onChange={event => updateForm("description", event.target.value)}/></label><label className="form-field">محصول مرتبط (اختیاری)<input list="segment-product-options" value={form.productName || selectedProduct?.name || ""} onChange={event => { const name = event.target.value; const match = products.find(product => product.name === name); setForm(current => ({ ...current, productName: name, productId: match?.id ?? "" })); }} placeholder="نام محصول تعریف‌شده را جستجو کنید" autoComplete="off"/><datalist id="segment-product-options">{products.map(product => <option key={product.id} value={product.name}>{product.status === "Active" ? "منتشرشده" : product.status}</option>)}</datalist><small>{selectedProduct ? `انتخاب‌شده: ${selectedProduct.name} · ${selectedProduct.status === "Active" ? "منتشرشده" : "در حال بررسی یا پیش‌نویس"}` : "نام را از پیشنهادها انتخاب کنید؛ متن دلخواه ذخیره نمی‌شود."}</small></label><label className="form-field">نوع شخصیت کسب‌وکار<select value={form.partyType} onChange={event => updateForm("partyType", event.target.value)}><option value="">همه انواع</option><option value="Natural">حقیقی</option><option value="Legal">حقوقی</option></select><small>یعنی حقیقی یا حقوقی بودن کسب‌وکار؛ نوع آگهی یا کانال انتشار نیست.</small></label></div>}
          {tab === 1 && <div className="segment-category-picker"><p>این درخت از همان دسته‌بندی‌های بخش {audienceLabel} استفاده می‌کند. می‌توانید چند دسته را انتخاب کنید. تیک هر مورد فقط همان دسته را می‌گیرد و زیر‌دسته‌ها باید جداگانه انتخاب شوند. اگر هیچ دسته‌ای را انتخاب نکنید، همهٔ دسته‌ها بررسی می‌شوند.</p><CategoryMultiPicker categories={categories} selectedIds={form.categoryIds} onChange={ids => updateForm("categoryIds", ids)}/></div>}
          {tab === 2 && <div className="segment-location-picker">
            <div className="segment-location-toolbar"><div><strong>محدودهٔ جغرافیایی</strong><p>برای دیدن شهرها، فلش کنار استان را بزنید. با انتخاب شهر، نتایج فقط به شهرهای انتخاب‌شده محدود می‌شود.</p></div><button type="button" className="button button-secondary" onClick={() => setForm(current => ({ ...current, provinces: [], cities: [] }))}>سراسر ایران</button></div>
            <div className={`segment-location-status${form.provinces.length || form.cities.length ? " is-filtered" : ""}`} aria-live="polite">{form.provinces.length || form.cities.length ? `محدودهٔ انتخاب‌شده: ${form.provinces.length.toLocaleString("fa-IR")} استان و ${form.cities.length.toLocaleString("fa-IR")} شهر` : "همهٔ استان‌ها و شهرها انتخاب شده‌اند."}</div>
            <LocationPicker geography={geography} provinces={form.provinces} cities={form.cities} onChange={(provinces, cities) => setForm(current => ({ ...current, provinces, cities }))}/>
            {!geography.some(x => x.city) && <small>مدیر می‌تواند فهرست شهرها را در تنظیمات فضای کاری تکمیل کند.</small>}
          </div>}
        </fieldset>
        {error && <p className="form-error" role="alert">{error}</p>}
        <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={busy} onClick={() => setEditing(null)}>انصراف</button>{tab > 0 && <button type="button" className="button button-secondary" disabled={busy} onClick={event => navigateStep(event, tab - 1)}>قبلی</button>}{tab < tabs.length - 1 ? <button type="button" className="button button-primary" disabled={busy} onClick={event => navigateStep(event, tab + 1)}>بعدی</button> : <button className="button button-primary" disabled={busy} type="submit">{busy ? "در حال ذخیره..." : "ذخیره گروه"}</button>}</div>
      </form>}
    </dialog>
  </main>;
}
