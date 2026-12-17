"use client";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { Folder, FolderOpen, Folders, Link2, Pencil, Plus, Search, Trash2, X } from "lucide-react";
import styles from "./category-tree.module.css";
import { apiFetch } from "@/lib/api";
import { DeleteDialog } from "@/components/record-dialog";
import { BusinessCategoryPicker, type BusinessCategory } from "@/components/business-category-picker";
import { CategorySourcesDialog } from "@/components/category-sources-dialog";

type CategoryDraft = Omit<BusinessCategory, "id"> & { id?: string };
type CategoryTreeNode = BusinessCategory & { organizationCount: number; children: CategoryTreeNode[] };
type CategoryTreeResponse = Omit<BusinessCategory, "parentName"> & { organizationCount: number; children: CategoryTreeResponse[] };

function addParentNames(nodes: CategoryTreeResponse[], parentName: string | null = null): CategoryTreeNode[] {
  return nodes.map(node => ({ ...node, parentName, children: addParentNames(node.children, node.name) }));
}

function filterNodes(nodes: CategoryTreeNode[], search: string): CategoryTreeNode[] {
  if (!search) return nodes;
  const needle = search.toLocaleLowerCase();
  return nodes.flatMap(node => {
    const children = filterNodes(node.children, search);
    return node.name.toLocaleLowerCase().includes(needle) || children.length ? [{ ...node, children }] : [];
  });
}

function CategoryDialog({ item, error, saving, onClose, onSave }: {
  item: CategoryDraft;
  error: string;
  saving: boolean;
  onClose: () => void;
  onSave: (name: string, parentId: string | null) => void;
}) {
  const dialog = useRef<HTMLDialogElement>(null);
  const [name, setName] = useState(item.name);
  const [parentId, setParentId] = useState<string | null>(item.parentId);
  const [parentName, setParentName] = useState(item.parentName ?? "");
  useEffect(() => {
    const current = dialog.current;
    current?.showModal();
    return () => current?.close();
  }, []);
  return <dialog ref={dialog} className="record-dialog" aria-labelledby="category-dialog-title" onCancel={e => { e.preventDefault(); if (!saving) onClose(); }}>
    <form onSubmit={e => { e.preventDefault(); if (name.trim() && !saving) onSave(name.trim(), parentId); }}>
      <div className="dialog-header"><div><h2 id="category-dialog-title">{item.id ? "ویرایش دسته" : item.parentId ? "افزودن زیردسته" : "دسته جدید"}</h2><p>دسته بدون پدر، دسته اصلی است. برای ساخت زیردسته، دستهٔ والد را انتخاب کنید.</p></div><button type="button" className="icon-button" onClick={onClose} disabled={saving} aria-label="بستن"><X size={20}/></button></div>
      <fieldset className="record-fieldset" disabled={saving}><div className="dialog-fields">
        <div className="form-field"><label htmlFor="category-name">نام دسته <b>*</b></label><input id="category-name" required maxLength={150} value={name} onChange={e => setName(e.target.value)}/></div>
        <div className="form-field"><label>دسته پدر</label><BusinessCategoryPicker value={parentId} selectedName={parentName} excludeId={item.id} onChange={(id, selected) => { setParentId(id); setParentName(selected); }}/></div>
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
  const [rootOpen, setRootOpen] = useState(true);
  const [searchOpen, setSearchOpen] = useState(false);
  const [collapsedMatches, setCollapsedMatches] = useState<Set<string>>(new Set());
  const [loading, setLoading] = useState(true);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState("");
  const [editing, setEditing] = useState<CategoryDraft | null>(null);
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

  async function save(name: string, parentId: string | null) {
    if (!editing || saving) return;
    setSaving(true); setError("");
    try {
      const response = await apiFetch(`/api/v1/business-categories${!editing.id ? "" : `/${editing.id}`}`, {
        method: !editing.id ? "POST" : "PUT",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ name, parentId }),
      });
      if (!response.ok) {
        const body = await response.json().catch(() => null);
        setError(body?.detail || body?.error || (response.status === 403 ? "نقش شما مجوز این عملیات را ندارد." : "ذخیره انجام نشد؛ نام و دسته پدر را بررسی کنید."));
        return;
      }
      if (parentId) setExpanded(current => new Set(current).add(parentId));
      setRootOpen(true);
      setQuery("");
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

  const renderNodes = (nodes: CategoryTreeNode[]): ReactNode => nodes.map(item => {
    const searching = Boolean(query.trim());
    const hasChildren = item.children.length > 0;
    const open = hasChildren && (searching ? !collapsedMatches.has(item.id) : expanded.has(item.id));
    function toggleFolder() {
      if (!searching) return toggle(item.id);
      const next = new Set(collapsedMatches);
      if (open) next.add(item.id); else next.delete(item.id);
      setCollapsedMatches(next);
    }
    const Icon = open ? FolderOpen : Folder;
    const label = <>
      <Icon size={17} fill="#ffda66" stroke="#996710" strokeWidth={1.4}/>
      <bdi>{item.name}</bdi>
      <span className={styles.count} title="تعداد کسب‌وکارهای مستقیم این دسته" aria-label={`${item.organizationCount} کسب‌وکار مستقیم`}>
        {item.organizationCount.toLocaleString("fa-IR")}
      </span>
    </>;
    return <li key={item.id}>
      <div className={styles.row}>
        {hasChildren
          ? <button className={styles.branch} aria-expanded={open} onClick={toggleFolder}>{label}</button>
          : <span className={styles.leaf}>{label}</span>}
        <div className={styles.tools}>
          <button className={styles.add} aria-label={`افزودن زیردسته به ${item.name}`} title="افزودن زیردسته"
            onClick={() => { setError(""); setEditing({ name: "", parentId: item.id, parentName: item.name }); }}><Plus/></button>
          <button aria-label={`ویرایش ${item.name}`} title="ویرایش" onClick={() => { setError(""); setEditing(item); }}><Pencil/></button>
          <button className={styles.remove} aria-label={`حذف ${item.name}`} title="حذف" onClick={() => { setError(""); setDeleting(item); }}><Trash2/></button>
          <button aria-label={`منابع ${item.name}`} title="منابع" onClick={() => setSourceCategory(item)}><Link2/></button>
        </div>
      </div>
      {open && <ul>{renderNodes(item.children)}</ul>}
    </li>;
  });

  return <main className={styles.page}>
    <section className={styles.tree} aria-label="دسته‌بندی کسب‌وکارها">
      <div className={styles.row}>
        <h1><button className={styles.branch} aria-expanded={rootOpen} onClick={() => setRootOpen(!rootOpen)}>
          <Folders size={17} fill="#b9ddf9" stroke="#326288"/>دسته‌بندی کسب‌وکارها
        </button></h1>
        <div className={styles.tools}>
          <button title="دسته جدید" aria-label="دسته جدید" onClick={() => { setError(""); setEditing({ name: "", parentId: null, parentName: null }); }}><Plus/></button>
          <button title="جستجوی دسته" aria-label="جستجوی دسته" aria-expanded={searchOpen}
            onClick={() => { setSearchOpen(!searchOpen); setRootOpen(true); setQuery(""); }}>{searchOpen ? <X/> : <Search/>}</button>
        </div>
      </div>
      {searchOpen && <input autoFocus type="search" className={styles.search} aria-label="نام دسته" placeholder="جستجوی دسته"
        value={query} onChange={event => { setQuery(event.target.value); setCollapsedMatches(new Set()); setRootOpen(true); }}
        onKeyDown={event => { if (event.key === "Escape") { setQuery(""); setSearchOpen(false); } }}/>}
      {error && !editing && !deleting && <p role="alert">{error}</p>}
      {rootOpen && (loading ? <p role="status">در حال دریافت…</p>
        : visible.length ? <ul>{renderNodes(visible)}</ul>
        : !error && <p>دسته‌ای پیدا نشد.</p>)}
    </section>
    {sourceCategory && <CategorySourcesDialog category={sourceCategory} onClose={() => setSourceCategory(null)}/>}
    {editing && <CategoryDialog item={editing} error={error} saving={saving} onClose={() => { setEditing(null); setError(""); }} onSave={(name, parentId) => void save(name, parentId)}/>}
    {deleting && <DeleteDialog name={deleting.name} sample={false} error={error} saving={saving} onClose={() => { setDeleting(null); setError(""); }} onConfirm={() => void remove()}/>}
  </main>;
}
