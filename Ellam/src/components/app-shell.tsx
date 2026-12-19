"use client";
import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { Activity, BarChart3, Box, ChevronDown, ChevronLeft, CircleHelp, LayoutDashboard, Menu, MessageSquareText, Search, Settings2, Sparkles, Target, Users, X } from "lucide-react";
import { getWorkspaceSection, workspaceNavigation } from "@/config/navigation";
import { SalesPath } from "./sales-path";
import { Brand } from "@/components/brand";
import { apiFetch } from "@/lib/api";

const icons = { box: Box, search: Search, users: Users, target: Target, message: MessageSquareText, activity: Activity, chart: BarChart3, settings: Settings2 };
export function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const currentSection = getWorkspaceSection(pathname);
  const router = useRouter();
  const [mobileOpen, setMobileOpen] = useState(false);
  const [expanded, setExpanded] = useState<string | null>(null);
  const [session, setSession] = useState<{ username: string; roles: string[] } | null>(null);
  useEffect(() => {
    if (pathname === "/login" || pathname.startsWith("/connect/")) return;
    const controller = new AbortController();
    apiFetch("/api/v1/auth/me", { signal: controller.signal }).then(async (response) => { if (response.ok) setSession(await response.json()); else setSession(null); }).catch(() => { if (!controller.signal.aborted) setSession(null); });
    return () => controller.abort();
  }, [pathname]);
  useEffect(() => {
    if (!mobileOpen) return;
    const onKeyDown = (event: KeyboardEvent) => { if (event.key === "Escape") setMobileOpen(false); };
    window.addEventListener("keydown", onKeyDown);
    return () => window.removeEventListener("keydown", onKeyDown);
  }, [mobileOpen]);
  if (pathname === "/login" || pathname.startsWith("/connect/")) return <>{children}</>;
  return <div className="app-layout">
    {mobileOpen && <button className="mobile-backdrop" aria-label="بستن منو" onClick={() => setMobileOpen(false)} />}
    <aside className={`sidebar ${mobileOpen ? "sidebar-open" : ""}`}>
      <div className="sidebar-brand"><Link href="/" onClick={() => setMobileOpen(false)}><Brand /></Link><button className="mobile-close icon-button" onClick={() => setMobileOpen(false)} aria-label="بستن منو"><X size={19}/></button></div>
      <div className="workspace"><div className="workspace-avatar">ا</div><div><strong>فضای کاری</strong><small>نسخه توسعه</small></div><ChevronDown size={16}/></div>
      <div className="nav-caption">فضای کاری</div>
      <nav aria-label="منوی اصلی" className="nav-scroll">
        <Link href="/" aria-current={pathname === "/" ? "page" : undefined} className={`nav-item ${pathname === "/" ? "active" : ""}`} onClick={() => { setExpanded(null); setMobileOpen(false); }}><LayoutDashboard size={19}/><span>پیشخوان</span></Link>
        {workspaceNavigation.map((group) => { const Icon = icons[group.icon as keyof typeof icons]; const active = currentSection === group; const open = expanded === group.id || (expanded === null && active); return <div key={group.id}><button type="button" className={`nav-item nav-toggle ${active ? "active-group" : ""}`} onClick={() => setExpanded(open ? "" : group.id)} aria-expanded={open}><Icon size={19}/><span>{group.label}</span><ChevronDown size={15} className={open ? "chevron-open" : ""}/></button>{open && <div className="subnav">{group.links.map((link) => <Link key={link.href} href={link.href} aria-current={pathname === link.href ? "page" : undefined} className={`subnav-link ${pathname === link.href ? "selected" : ""}`} onClick={() => { setExpanded(group.id); setMobileOpen(false); }}>{link.label}</Link>)}</div>}</div>; })}
      </nav>
      <div className="sidebar-bottom"><div className="help-card"><Sparkles size={18}/><div><strong>با اعلام همراه باشید</strong><p>همه چیز برای یک فروش هوشمند، در یک جا.</p></div></div><div className="sidebar-footer"><CircleHelp size={17}/><span>نسخه نمایشی اعلام</span></div></div>
    </aside>
    <div className="main-area"><header className="topbar"><button className="mobile-menu icon-button" aria-label="باز کردن منو" aria-expanded={mobileOpen} onClick={() => setMobileOpen(true)}><Menu size={21}/></button><div className="topbar-greeting"><span>فضای کاری</span><ChevronLeft size={14}/><strong>{pathname === "/" ? "خانه" : currentSection?.label ?? "صفحه موردنظر"}</strong></div><div className="topbar-actions"><span className="demo-chip"><span/> نسخه توسعه</span><div className="top-divider"/>{session ? <><div className="user-avatar">{session.username.slice(0, 1)}</div><div className="user-info"><strong>{session.username}</strong><small>{session.roles.join("، ")}</small></div><Link className="session-link" href="/change-password">تغییر گذرواژه</Link><button type="button" className="session-link" onClick={async () => { try { const result = await apiFetch("/api/v1/auth/logout", { method: "POST" }); if (result.ok) { setSession(null); router.push("/login"); } } catch { /* Retain the displayed session if logout cannot reach the server. */ } }}>خروج</button></> : <Link className="session-link" href="/login">ورود</Link>}</div></header>{session && <SalesPath path={pathname}/>}{children}</div>
  </div>;
}
