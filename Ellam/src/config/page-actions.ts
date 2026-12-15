export type PageActions = { add?: string; edit?: boolean; remove?: boolean; extraFields?: string[]; statuses?: string[] };

// Actions are deliberately explicit: audit records, metrics and runtime events are read-only.
const actions: Record<string, PageActions> = {
  "products/catalog": { add: "محصول یا خدمت جدید", edit: true, remove: true },
  "products/knowledge": { add: "سند جدید", edit: true, remove: true },
  "products/pricing": { edit: true },
  "discovery/research": { add: "مطالعه جدید", edit: true, remove: true, statuses: ["در حال بررسی", "تکمیل شده"] },
  "discovery/segments": { add: "بخش مشتری جدید", edit: true, remove: true, statuses: ["فعال", "پیش‌نویس"] },
  "contacts/sources": { add: "منبع جدید", edit: true, remove: true },
  "discovery/plans": { add: "برنامه جستجوی جدید", edit: true, remove: true, statuses: ["پیش‌نویس", "فعال"] },
  "contacts/organizations": { add: "کسب‌وکار جدید", edit: true, remove: true },
  "contacts/people": { add: "مخاطب جدید", edit: true, remove: true },
  "sales/campaigns": { add: "کمپین جدید", edit: true, remove: true, extraFields: ["هدف کمپین", "کانال پیشنهادی", "بودجه", "تاریخ شروع", "تاریخ پایان"], statuses: ["پیش‌نویس", "در حال بررسی", "تأیید شده", "زمان‌بندی شده", "در حال اجرا", "متوقف شده", "تکمیل شده", "لغو شده", "ناموفق"] },
  "sales/opportunities": { add: "فرصت جدید", edit: true, remove: true },
  "sales/tasks": { add: "وظیفه جدید", edit: true, remove: true },
  "sales/quotes": { add: "پیشنهاد جدید", edit: true, remove: true },
  "messages/drafts": { add: "پیش‌نویس جدید", edit: true, remove: true },
  "settings/users": { add: "کاربر نمونه جدید", edit: true, remove: true },
  "settings/workspace": { edit: true },
  "settings/budgets": { add: "بودجه جدید", edit: true, remove: true },
  "settings/policies": { edit: true },
};

export function getPageActions(section: string, page: string): PageActions {
  return actions[`${section}/${page}`] ?? {};
}
