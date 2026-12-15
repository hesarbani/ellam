"use client";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import Link from "next/link";
import { ChevronDown, ChevronLeft, FolderTree, Link2, Pencil, Plus, Search, Trash2, X } from "lucide-react";
import { apiFetch } from "@/lib/api";
import { DeleteDialog } from "@/components/record-dialog";
import { BusinessCategoryPicker, type BusinessCategory } from "@/components/business-category-picker";
import { CategorySourcesDialog } from "@/components/category-sources-dialog";

type CategoryTreeNode = BusinessCategory & { children: CategoryTreeNode[] };
type CategoryTreeResponse = Omit<BusinessCategory, "parentName"> & { children: CategoryTreeResponse[] };

function addParentNames(nodes: CategoryTreeResponse[], parentName: string | null = null): CategoryTreeNode[] {
  return nodes.map(node => ({ ...node, parentName, children: addParentNames(node.children, node.name) }));
}

function countNodes(nodes: CategoryTreeNode[]): number {
  return nodes.reduce((count, node) => count + 1 + countNodes(node.children), 0);
}

function filterNodes(nodes: CategoryTreeNode[], search: string): CategoryTreeNode[] {
  if (!search) return nodes;
  const needle = search.toLocaleLowerCase();
  return nodes.flatMap(node => {
    const children = filterNodes(node.children, search);
    return node.name.toLocaleLowerCase().includes(needle) || children.length ? [{ ...node, children }] : [];
  });
}

function collectExpandable(nodes: CategoryTreeNode[], ids = new Set<string>()): Set<string> {
  for (const node of nodes) {
    if (node.children.length) ids.add(node.id);
    collectExpandable(node.children, ids);
  }
  return ids;
}

function CategoryDialog({ item, error, saving, onClose, onSave }: {
  item: BusinessCategory | "new";
  error: string;
  saving: boolean;
  onClose: () => void;
  onSave: (name: string, parentId: string | null) => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [name, setName] = useState(item === "new" ? "" : item.name);
  const [parentId, setParentId] = useState<string | null>(item === "new" ? null : item.parentId);
  const [parentName, setParentName] = useState(item === "new" ? "" : item.parentName ?? "");
  useEffect(() => {
    const current = dialog.current;
    current?.showModal();
    return () => current?.close();
  }, []);
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="category-dialog-title" onCancel={e => { e.preventDefault(); if (!saving) onClose(); }}>
    <form onSubmit={e => { e.preventDefault(); if (name.trim() && !saving) onSave(name.trim(), parentId); }}>
      <div className="dialog-header"><div><h2 id="category-dialog-title">{item === "new" ? "دسته جدید" : "ویرایش دسته"}</h2><p>دسته بدون پدر، دسته اصلی است. برای ساخت زیردسته، دستهٔ والد را انتخاب کنید.</p></div><button type="button" className="icon-button" onClick={onClose} disabled={saving} aria-label="بستن"><X size={20}/></button></div>
      <fieldset className="record-fieldset" disabled={saving}><div className="dialog-fields">
        <div className="form-field"><label htmlFor="category-name">نام دسته <b>*</b></label><input id="category-name" required maxLength={150} value={name} onChange={e => setName(e.target.value)}/></div>
        <div className="form-field"><label>دسته پدر</label><BusinessCategoryPicker value={parentId} selectedName={parentName} excludeId={item === "new" ? undefined : item.id} onChange={(id, selected) => { setParentId(id); setParentName(selected); }}/></div>
      </div></fieldset>
      {error && <p className="form-error" role="alert">{error}</p>}
      <div className="dialog-actions"><button type="button" className="button button-secondary" disabled={saving} onClick={onClose}>انصراف</button><button type="submit" className="button button-primary" disabled={saving}>{saving ? "در حال ذخیره..." : "ذخیره"}</button></div>
    </form>
  </dialog>;
}

export function BusinessCategoriesPage() {
  const [items, setItems] = useState<CategoryTreeNode[]>([]);
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const [query, setQuery] = useState("");
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [editing, setEditing] = useState<BusinessCategory | "new" | null>(null);
  const [deleting, setDeleting] = useState<BusinessCategory | null>(null);
  const [sourceCategory, setSourceCategory] = useState<BusinessCategory | null>(null);

  const load = useCallback(async (signal?: AbortSignal) => {
    setLoading(true);
    setError("");
    try {
      const response = await apiFetch("/api/v1/business-categories/tree", { signal });
      if (!response.ok) throw new Error();
      const data = addParentNames(await response.json() as CategoryTreeResponse[]);
      if (signal?.aborted) return;
      setItems(data);
      setTotal(countNodes(data));
      setExpanded(current => current.size ? current : new Set(data.filter(node => node.children.length).map(node => node.id)));
    } catch {
      if (!signal?.aborted) setError("دریافت درخت دسته‌ها ممکن نشد؛ اتصال و دسترسی خود را بررسی کنید.");
    } finally {
      if (!signal?.aborted) setLoading(false);
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => void load(controller.signal), 250);
    return () => { window.clearTimeout(timer); controller.abort(); };
  }, [load]);

  const visible = useMemo(() => filterNodes(items, query.trim()), [items, query]);
  const toggle = (id: string) => setExpanded(current => {
    const next = new Set(current);
    if (next.has(id)) next.delete(id); else next.add(id);
    return next;
  });
  const openAll = () => setExpanded(collectExpandable(items));
  const closeAll = () => setExpanded(new Set());

  async function save(name: string, parentId: string | null) {
    if (!editing || saving) return;
    setSaving(true); setError("");
    try {
      const response = await apiFetch(`/api/v1/business-categories${editing === "new" ? "" : `/${editing.id}`}`, {
        method: editing === "new" ? "POST" : "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ name, parentId }),
      });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setError(body?.detail || body?.error || (response.status === 403 ? "نقش شما مجوز این عملیات را ندارد." : "ذخیره انجام نشد؛ نام و دسته پدر را بررسی کنید."));
        return;
      }
      setEditing(null);
      await load();
    } catch { setError("اتصال به سرور برقرار نشد."); }
    finally { setSaving(false); }
  }

  async function remove() {
    if (!deleting || saving) return;
    setSaving(true); setError("");
    try {
      const response = await apiFetch(`/api/v1/business-categories/${deleting.id}`, { method: "DELETE" });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setError(body?.detail || body?.error || "حذف انجام نشد؛ دسته وابسته یا دسترسی را بررسی کنید.");
        return;
      }
      setDeleting(null);
      await load();
    } catch { setError("اتصال به سرور برقرار نشد."); }
    finally { setSaving(false); }
  }

  const renderNodes = (nodes: CategoryTreeNode[], depth = 0): ReactNode => nodes.map(item => {
    const hasChildren = item.children.length > 0;
    const isOpen = query.trim() ? true : expanded.has(item.id);
    return <li key={item.id} role="treeitem" aria-selected={false} aria-expanded={hasChildren ? isOpen : undefined}>
      <div className="business-category-tree-row">
        <div className="business-category-main" style={{ paddingInlineStart: `${depth * 22}px` }}>
        {hasChildren
          ? <button type="button" className="business-category-expander" onClick={() => toggle(item.id)} aria-label={`${isOpen ? "بستن" : "بازکردن"} زیرمجموعه‌های ${item.name}`} aria-expanded={isOpen}>{isOpen ? <ChevronDown size={16}/> : <ChevronLeft size={16}/>}</button>
          : <span className="business-category-expander-spacer"><FolderTree size={13}/></span>}
        <strong className="business-category-name">{item.name}</strong>
        </div>
        <span className="business-category-parent">{item.parentName || "دسته اصلی"}</span>
        <div className="row-actions"><button type="button" className="row-action" aria-label={`منابع ${item.name}`} title="مشاهده منابع دسته" onClick={() => setSourceCategory(item)}><Link2 size={16}/></button><button type="button" className="row-action" aria-label={`ویرایش ${item.name}`} onClick={() => { setError(""); setEditing(item); }}><Pencil size={16}/></button><button type="button" className="row-action delete-action" aria-label={`حذف ${item.name}`} onClick={() => { setError(""); setDeleting(item); }}><Trash2 size={16}/></button></div>
      </div>
      {hasChildren && isOpen && <ul role="group">{renderNodes(item.children, depth + 1)}</ul>}
    </li>;
  });

  const visibleCount = query.trim() ? countNodes(visible) : total;
  return <main className="page-content">
    <div className="breadcrumbs"><Link href="/">پیشخوان</Link> / بانک اطلاعاتی / دسته‌بندی</div>
    <div className="page-heading"><div><div className="eyebrow"><span/> بانک اطلاعاتی</div><h1>دسته‌بندی کسب‌وکارها</h1><p>دسته‌های اصلی و زیرمجموعه‌های آن‌ها را در ساختار درختی مدیریت کنید.</p></div><button type="button" className="button button-primary" onClick={() => { setError(""); setEditing("new"); }}><Plus size={18}/> دسته جدید</button></div>
    {error && !editing && !deleting && <div className="notice" role="alert">{error}</div>}
    <section className="panel table-panel">
      <div className="panel-header"><div><h2>درخت دسته‌ها</h2><p>{visibleCount.toLocaleString("fa-IR")} مورد{query.trim() ? " منطبق" : ""}</p></div>
        <div className="business-category-toolbar"><label className="search-box"><Search size={17}/><span className="sr-only">جستجو</span><input value={query} onChange={e => setQuery(e.target.value)} placeholder="جستجوی نام دسته"/></label><button type="button" className="button button-secondary" onClick={openAll} disabled={loading || !items.length}>بازکردن همه</button><button type="button" className="button button-secondary" onClick={closeAll} disabled={loading || !items.length}>بستن همه</button></div>
      </div>
      <div className="business-category-tree-wrap">
        {loading ? <div className="empty-state">در حال دریافت درخت دسته‌ها...</div> : visible.length
          ? <ul className="business-category-tree" role="tree" aria-label="ساختار دسته‌بندی کسب‌وکارها"><li className="business-category-tree-heading" role="presentation"><span>نام دسته</span><span>دسته پدر</span><span>عملیات</span></li>{renderNodes(visible)}</ul>
          : <div className="empty-state">دسته‌ای پیدا نشد.</div>}
      </div>
    </section>
    {sourceCategory && <CategorySourcesDialog category={sourceCategory} onClose={() => setSourceCategory(null)}/>}
    {editing && <CategoryDialog item={editing} error={error} saving={saving} onClose={() => { setEditing(null); setError(""); }} onSave={(name, parentId) => void save(name, parentId)}/>}
    {deleting && <DeleteDialog name={deleting.name} sample={false} error={error} saving={saving} onClose={() => { setDeleting(null); setError(""); }} onConfirm={() => void remove()}/>}
  </main>;
}
