export type PageDefinition = { slug: string; label: string; description: string };
export type SectionDefinition = { slug: string; label: string; icon: string; pages: PageDefinition[] };
export type WorkspaceLink = { label: string; href: string };
export type WorkspaceSection = { id: string; label: string; icon: string; links: WorkspaceLink[] };

export const audienceLabel = "کشف و مدیریت مخاطبان";

const page = (slug: string, label: string, description: string): PageDefinition => ({ slug, label, description });
export const navigation: SectionDefinition[] = [
  { slug: "products", label: "محصولات و دانش", icon: "box", pages: [
    page("catalog", "محصولات", "محصولات و خدماتی که برای فروش تعریف کرده‌اید."),
    page("knowledge", "پایگاه دانش", "اسناد و اطلاعات تأییدشده برای پاسخ‌گویی دقیق‌تر."),
    page("pricing", "قواعد قیمت", "مدیریت قیمت و تاریخچهٔ نرخ محصولات و خدمات."),
  ]},
  { slug: "discovery", label: audienceLabel, icon: "users", pages: [
    page("segments", "گروه‌های هدف", "گروه‌های هدف و مشخصات مشتری ایده‌آل."),
  ]},
  { slug: "contacts", label: audienceLabel, icon: "users", pages: [
    page("sources", "منابع اطلاعاتی", "منابع پیشنهادی و وضعیت بررسی مجوز آن‌ها."),
    page("advertisements", "آگهی‌های منابع", "مشاهدهٔ آگهی‌های ثبت‌شده و بررسی هویت آگهی‌دهندگان."),
    page("business-categories", "دسته‌بندی کسب‌وکارها", "مدیریت دسته‌ها و زیردسته‌های کسب‌وکارها."),
    page("organizations", "کسب‌وکارها", "نمایی یکپارچه از کسب‌وکارهای ثبت‌شده."),
    page("people", "مخاطبان", "مخاطبان و اطلاعات مرتبط با کسب‌وکارها."),
    page("quality", "کیفیت و موارد تکراری", "بررسی تعارض‌ها، تکرارها و اطلاعات ناقص."),
    page("permissions", "رضایت و منع تماس", "مدیریت وضعیت اجازه ارتباط و درخواست‌های عدم تماس."),
  ]},
  { slug: "sales", label: "فروش و کمپین‌ها", icon: "target", pages: [
    page("campaigns", "کمپین‌ها", "برنامه‌های فروش و ارتباط با مشتریان."),
    page("opportunities", "فرصت‌های فروش", "فرصت‌های فروش و مرحله رسیدگی به آن‌ها."),
    page("tasks", "وظایف و پیگیری‌ها", "فعالیت‌های فروش و پیگیری‌های کارشناسان."),
    page("quotes", "پیشنهادها و پیش‌فاکتورها", "پیشنهادهای فروش و اعتبار آن‌ها."),
    page("handoffs", "تحویل به کارشناس", "پرونده‌های آماده بررسی توسط کارشناس انسانی."),
    page("deals", "معاملات", "معاملات ثبت‌شده و وضعیت تأیید انسانی."),
  ]},
  { slug: "messages", label: "پیام‌ها", icon: "message", pages: [
    page("inbox", "صندوق پیام", "پیام‌های دریافتی و گفتگوهای نیازمند رسیدگی."),
    page("drafts", "پیش‌نویس‌ها", "پاسخ‌های پیشنهادی در انتظار بررسی."),
    page("channels", "کانال‌های ارتباطی", "کانال‌ها و وضعیت اتصال و قابلیت‌های آن‌ها."),
  ]},
  { slug: "operations", label: "مرکز نظارت", icon: "activity", pages: [
    page("approvals", "تأییدها", "اقدامات و اطلاعاتی که نیازمند تصمیم انسان هستند."),
    page("agents", "ایجنت‌ها", "نقش‌ها و وضعیت ایجنت‌های هوشمند."),
    page("audit", "رویدادها و ممیزی", "رویدادهای ثبت‌شده و تغییرات مهم سامانه."),
    page("errors", "خطاها", "خطاهای عملیات و موارد نیازمند پیگیری."),
  ]},
  { slug: "reports", label: "گزارش‌ها", icon: "chart", pages: [
    page("overview", "نمای کلی", "شمار اطلاعات ثبت‌شده در سامانه."),
    page("sales", "عملکرد فروش", "گزارش نسخه فعلی فرصت‌ها و وظایف فروش."),
    page("channels", "عملکرد کانال‌ها", "شمار پیام‌های ثبت‌شده و وضعیت کانال‌های ارتباطی."),
    page("costs", "هزینه و بودجه", "بودجهٔ برنامه‌ریزی‌شده کمپین و پوشش اطلاعات هزینه."),
  ]},
  { slug: "settings", label: "تنظیمات", icon: "settings", pages: [
    page("workspace", "فضای کاری", "نام و منطقه زمانی فضای کاری."),
    page("users", "کاربران و نقش‌ها", "کاربران، نقش‌ها و دسترسی‌های فضای کاری."),
    page("integrations", "اتصال‌ها", "تنظیم و بررسی اتصال هوش مصنوعی و مشاهده وضعیت اتصال‌های سامانه."),
    page("budgets", "بودجه و محدودیت‌ها", "واحد پول، سقف هر کمپین و محدودیت اجرای آزمایشی."),
    page("policies", "سیاست‌ها و نگهداری", "مشاهده سیاست‌های رضایت تماس، انتقال داده و نگهداری."),
  ]},
];

// User-facing navigation follows the product tasks in the approved workflow.
// Existing route slugs remain unchanged so bookmarks and integrations keep working.
export const workspaceNavigation: WorkspaceSection[] = [
  { id: "products", label: "محصولات و خدمات", icon: "box", links: [
    { label: "محصولات و خدمات", href: "/products/catalog" },
    { label: "دانش پاسخ‌گویی", href: "/products/knowledge" },
    { label: "قواعد قیمت", href: "/products/pricing" },
  ] },
  { id: "audience", label: audienceLabel, icon: "users", links: [
    { label: "دسته‌بندی کسب‌وکارها", href: "/contacts/business-categories" },
    { label: "کسب‌وکارها", href: "/contacts/organizations" },
    { label: "مخاطبان", href: "/contacts/people" },
    { label: "گروه‌های هدف", href: "/discovery/segments" },
    { label: "منابع اطلاعاتی", href: "/contacts/sources" },
    { label: "آگهی‌های منابع", href: "/contacts/advertisements" },
    { label: "کیفیت و موارد تکراری", href: "/contacts/quality" },
  ] },
  { id: "communications", label: "ارتباطات", icon: "message", links: [
    { label: "صندوق گفتگوها", href: "/messages/inbox" },
    { label: "پیش‌نویس‌ها", href: "/messages/drafts" },
    { label: "کانال‌ها و اتصال‌ها", href: "/messages/channels" },
  ] },
  { id: "sales", label: "فروش و پیگیری", icon: "target", links: [
    { label: "کمپین‌ها", href: "/sales/campaigns" },
    { label: "وظایف و پیگیری‌ها", href: "/sales/tasks" },
  ] },
  { id: "reports", label: "گزارش‌ها", icon: "chart", links: [
    { label: "نمای کلی", href: "/reports/overview" },
    { label: "عملکرد فروش", href: "/reports/sales" },
    { label: "عملکرد کانال‌ها", href: "/reports/channels" },
    { label: "هزینه و بودجه", href: "/reports/costs" },
  ] },
  { id: "settings", label: "تنظیمات و نظارت", icon: "settings", links: [
    { label: "کاربران و نقش‌ها", href: "/settings/users" },
    { label: "اتصال‌ها", href: "/settings/integrations" },
    { label: "بودجه و محدودیت‌ها", href: "/settings/budgets" },
    { label: "سیاست‌ها و نگهداری", href: "/settings/policies" },
    { label: "تأییدهای در انتظار", href: "/operations/approvals" },
    { label: "تنظیمات فضای کار", href: "/settings/workspace" },
    { label: "پردازشگرها", href: "/operations/agents" },
    { label: "ممیزی", href: "/operations/audit" },
    { label: "خطاهای صف", href: "/operations/errors" },
  ] },
];

export function getWorkspaceSection(pathname: string) {
  if (pathname.startsWith("/sales/")) {
    return workspaceNavigation.find((section) => section.id === "sales");
  }
  if (pathname === "/contacts/permissions") {
    return workspaceNavigation.find((section) => section.id === "audience");
  }
  return workspaceNavigation.find((section) => section.links.some((link) => link.href === pathname));
}
export function findPage(section: string, slug: string) { const group = navigation.find((item) => item.slug === section); const item = group?.pages.find((entry) => entry.slug === slug); return group && item ? { group, item } : undefined; }
