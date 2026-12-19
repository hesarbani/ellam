"use client";

import { useEffect, useRef, useState, type FormEvent } from "react";
import { BookOpen, Search } from "lucide-react";
import { apiFetch } from "@/lib/api";

type Evidence = { kind: "answer" | "document"; id: string; title: string; text: string; revision: number; position: number };
type Results = { items: Evidence[]; semantic: boolean; pinned: boolean; totalSources: number; shortlisted: number; warning?: string; escalation_reason?: string };

export function KnowledgeRetrieval({ productId, campaign }: { productId: string; campaign?: {id:string; name:string; revision:number} }) {
  const [query, setQuery] = useState("");
  const [semantic, setSemantic] = useState(false);
  const [data, setData] = useState<Results>();
  const [error, setError] = useState("");
  const [busy, setBusy] = useState(false);
  const active = useRef<AbortController | null>(null);
  useEffect(() => () => active.current?.abort(), []);

  async function search(event: FormEvent) {
    event.preventDefault();
    if (busy || query.trim().length < 2) return;
    const controller = new AbortController();
    active.current = controller;
    setBusy(true); setData(undefined); setError("");
    try {
      const response = await apiFetch("/api/v1/products/" + productId + "/knowledge/retrieve", {
        method: "POST", signal: controller.signal, headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ query: query.trim(), semantic, campaignId: campaign?.id, campaignRevision: campaign?.revision }),
      });
      if (!response.ok) {
        const detail = await response.json().catch(()=>null);
        setError(detail?.error ?? (response.status === 401 ? "دوباره وارد سامانه شوید." : response.status === 400 ?
          "حداقل دو نویسه شامل حرف یا عدد وارد کنید." : "جستجو انجام نشد. دسترسی به محصول و اتصال سرور را بررسی کنید."));
        return;
      }
      setData(await response.json());
    } catch { if (!controller.signal.aborted) setError("ارتباط با سرور برقرار نشد."); }
    finally { setBusy(false); }
  }

  return <section className="my-5 rounded-2xl border border-indigo-100 bg-indigo-50/50 p-5" aria-label="جستجوی دانش مصوب">
    <h3 className="flex items-center gap-2 font-bold text-indigo-900"><BookOpen size={19}/>
      {campaign ? "بررسی شواهد محصول در کمپین " + campaign.name : "جستجو در دانش تأییدشده"}
    </h3>
    <p className="my-2 text-sm text-slate-600">فقط پاسخ‌ها و اسناد مصوب این محصول که اجازهٔ مشاهده دارید بررسی می‌شوند. متن هر نتیجه مستقیماً از منبع آمده است.</p>
    <form onSubmit={search}>
      <div className="flex flex-wrap items-end gap-3">
        <label className="form-field min-w-0 flex-1">موضوع یا پرسش
          <input required minLength={2} maxLength={300} disabled={busy} value={query} placeholder="مثلاً شرایط پشتیبانی چیست؟"
            onChange={event => { setQuery(event.target.value); setData(undefined); setError(""); }}/>
        </label>
        {busy ? <button type="button" className="button button-secondary" onClick={()=>active.current?.abort()}>توقف جستجو</button> :
          <button type="submit" className="button button-primary" disabled={query.trim().length < 2}><Search size={16}/>جستجو</button>}
      </div>
      <label className="mt-3 flex items-center gap-2 text-sm"><input type="checkbox" checked={semantic} disabled={busy}
        onChange={event=>{ setSemantic(event.target.checked); setData(undefined); }}/>
        جستجوی معنایی با پردازش متن و پرسش در Ollama همین سرور
      </label>
    </form>
    {busy && <p role="status">در حال بررسی منابع…</p>}
    {error && <p className="form-error" role="alert">{error}</p>}
    {data && <div className="mt-4 grid gap-3">
      {data.warning && <p className="notice" role="status">{data.warning}</p>}
      {data.pinned && <p>فقط شواهد نسخهٔ ارسال‌شده برای بازبینی که همچنان تأیید دارند نمایش داده می‌شوند.</p>}
      {data.escalation_reason === "verify_relevance" && <p>پیش از استفاده، ارتباط گزیده با پرسش را بررسی کنید.</p>}
      <p role="status">{data.items.length ? (data.semantic ? "نتایج معنایی و واژه‌ای" : "نتایج واژه‌ای") + " · " + data.items.length.toLocaleString("fa-IR") + " گزیده" :
        data.totalSources ? "شاهد مرتبطی پیدا نشد." : "منبع تأییدشده‌ای برای نمایش وجود ندارد."}</p>
      {data.semantic && data.shortlisted < data.totalSources && <p>مقایسهٔ برداری روی {data.shortlisted.toLocaleString("fa-IR")} گزیدهٔ نخست از نظر تطبیق واژه‌ها انجام شد.</p>}
      {data.items.map(item => <article key={item.kind+item.id+":"+item.position} className="rounded-xl border border-slate-200 bg-white p-4">
        <div className="flex flex-wrap justify-between gap-2"><h4 className="font-bold">{item.title}</h4>
          <small className="text-slate-600">{item.kind==="answer" ? "پاسخ تأییدشده" : "سند · نویسه " + (item.position+1).toLocaleString("fa-IR")} · نسخه {item.revision.toLocaleString("fa-IR")}</small>
        </div>
        <p dir="auto" className="mt-2 whitespace-pre-wrap break-words leading-7">{item.text}</p>
      </article>)}
    </div>}
  </section>;
}
