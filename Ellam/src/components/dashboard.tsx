"use client";
import { useEffect, useState } from "react";
import Link from "next/link";
import { ArrowLeft, BarChart3, Box, Building2, ClipboardList, Compass, MessageCircle, Search, UsersRound } from "lucide-react";
import { apiFetch } from "@/lib/api";

type Summary = { products: number; organizations: number; contacts: number; draftCampaigns: number };
const cards = [
  { key: "products", label: "محصولات و خدمات", href: "/products/catalog", icon: Box, color: "violet" },
  { key: "organizations", label: "کسب‌وکارها", href: "/contacts/organizations", icon: Building2, color: "blue" },
  { key: "contacts", label: "مخاطبان", href: "/contacts/people", icon: UsersRound, color: "orange" },
  { key: "draftCampaigns", label: "کمپین‌های پیش‌نویس", href: "/sales/campaigns", icon: ClipboardList, color: "green" },
] as const;
const shortcuts = [
  { title: "محصولات و خدمات", detail: "معرفی محصول و دانش پاسخ‌گویی", href: "/products/catalog", icon: Box, tone: "violet" },
  { title: "کشف مخاطب", detail: "تعریف گروه هدف و منابع کشف", href: "/discovery/segments", icon: Search, tone: "blue" },
  { title: "بانک مخاطبان", detail: "جستجو در داده‌های موجود", href: "/contacts/organizations", icon: UsersRound, tone: "purple" },
  { title: "ارتباطات", detail: "صندوق گفتگوها و کانال‌ها", href: "/messages/inbox", icon: MessageCircle, tone: "orange" },
  { title: "فروش و پیگیری", detail: "فرصت‌ها، وظایف و کمپین‌ها", href: "/sales/opportunities", icon: BarChart3, tone: "green" },
] as const;

export function Dashboard() {
  const [summary, setSummary] = useState<Summary | null>(null);
  const [message, setMessage] = useState("در حال دریافت اطلاعات...");
  useEffect(() => {
    const controller = new AbortController();
    apiFetch("/api/v1/reports/overview", { signal: controller.signal }).then(async (response) => {
      if (response.status === 401) { setMessage("برای دیدن آمار فضای کاری وارد حساب شوید."); return; }
      if (!response.ok) throw new Error();
      setSummary(await response.json()); setMessage("");
    }).catch(() => { if (!controller.signal.aborted) setMessage("آمار فعلاً دریافت نشد؛ اتصال سرور را بررسی کنید."); });
    return () => controller.abort();
  }, []);

  return <main className="page-content dashboard">
    <section className="welcome-hero">
      <div className="welcome-copy">
        <div className="eyebrow"><span/> دستیار هوشمند فروش</div>
        <h1>به اعلام خوش آمدید</h1>
        <p>محصول یا خدمت خود را معرفی کنید، مخاطبان مناسب را از داده‌های موجود پیدا کنید و مسیر فروش را از همین‌جا ادامه دهید.</p>
        <Link href="/products/catalog" className="button button-primary welcome-cta">شروع فروش جدید <ArrowLeft size={17}/></Link>
      </div>
      <div className="welcome-art" aria-hidden="true"><div className="welcome-art-orbit"><Compass size={64}/><span><Box size={28}/></span></div></div>
    </section>

    {message && <div className="notice dashboard-notice" role="status">{message} {message.includes("وارد") && <Link href="/login">ورود</Link>}</div>}

    <section className="dashboard-shortcuts" aria-label="میانبرهای اصلی">
      {shortcuts.map(({ title, detail, href, icon: Icon, tone }) => <Link href={href} className="shortcut-card" key={title}>
        <span className={`shortcut-icon ${tone}`}><Icon size={22}/></span>
        <strong>{title}</strong><small>{detail}</small><ArrowLeft className="shortcut-arrow" size={16}/>
      </Link>)}
    </section>

    <section className="dashboard-data-section">
      <div className="section-heading"><div><div className="section-kicker">نمای زنده فضای کاری</div><h2>اطلاعات ثبت‌شده</h2><p>شمارنده‌ها از گزارش واقعی سامانه دریافت می‌شوند.</p></div><Link href="/reports/overview" className="outline-link">گزارش‌ها <ArrowLeft size={15}/></Link></div>
      <div className="stats-grid" aria-label="اطلاعات ثبت‌شده">{cards.map(({ key, label, href, icon: Icon, color }) => <Link href={href} className="stat-card" key={key}>
        <div className="stat-top"><span>{label}</span><div className={`stat-icon ${color}`}><Icon size={20}/></div></div>
        <strong className="stat-value">{summary ? summary[key].toLocaleString("fa-IR") : "—"}</strong><span className="stat-bottom">رفتن به فهرست</span>
      </Link>)}</div>
    </section>
  </main>;
}
