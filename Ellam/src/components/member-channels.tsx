"use client";
import { useState } from "react";
import { apiFetch } from "@/lib/api";
import { Pagination } from "./pagination";

const states: Record<string, string> = {
  Allowed: "رضایت ثبت شده",
  Suppressed: "منع تماس",
  Revoked: "لغو رضایت",
  NoConsent: "فاقد رضایت",
  Ambiguous: "شواهد متعارض",
};
type Entry = {
  id: string;
  name: string;
  sms: string;
  email: string;
  hasPhone: boolean;
};

export function MemberChannels({ id }: { id: string }) {
  const [purpose, setPurpose] = useState("");
  const [data, setData] = useState<{
    items: Entry[];
    total: number;
    page: number;
  }>();
  const [busy, setBusy] = useState(false),
    [error, setError] = useState("");
  async function check(page: number) {
    setBusy(true);
    setError("");
    setData(undefined);
    try {
      const response = await apiFetch(
        "/api/v1/workspace-views/organizations/" +
          id +
          "/channels?" +
          new URLSearchParams({ page: String(page), purpose: purpose.trim() }),
      );
      if (!response.ok) {
        setError(
          response.status === 403
            ? "بررسی رضایت فقط برای مدیر یا مالک مجاز است."
            : "بررسی رضایت انجام نشد.",
        );
        return;
      }
      setData({ ...(await response.json()), page });
    } catch {
      setError("اتصال به سرور برقرار نشد.");
    } finally {
      setBusy(false);
    }
  }
  return (
    <details>
      <summary>بررسی کانال‌ها</summary>
      <form
        className="my-2 min-w-64"
        onSubmit={(event) => {
          event.preventDefault();
          void check(1);
        }}
      >
        <label className="form-field">
          هدف دقیق ارتباط
          <input
            required
            maxLength={100}
            disabled={busy}
            value={purpose}
            onChange={(event) => {
              setPurpose(event.target.value);
              setData(undefined);
              setError("");
            }}
          />
        </label>
        <button
          className="button button-secondary"
          disabled={busy || !purpose.trim()}
        >
          {busy ? "در حال بررسی…" : "بررسی رضایت"}
        </button>
      </form>
      {error && <p role="alert">{error}</p>}
      {data && (
        <div role="status">
          {data.items.map((contact) => (
            <div key={contact.id} className="mb-2 rounded-lg bg-slate-50 p-2">
              <strong>{contact.name}</strong>
              <p>
                پیامک · {states[contact.sms] ?? "نامشخص"}
                {!contact.hasPhone && " · فاقد شماره"}
              </p>
              <p>ایمیل · {states[contact.email] ?? "نامشخص"}</p>
            </div>
          ))}
          {!data.total
            ? "مخاطب مرتبط ندارد."
            : "نتیجهٔ فعلی برای ارسال کافی نیست."}
          {data.total > 20 && (
            <Pagination
              page={data.page}
              pageSize={20}
              total={data.total}
              onPageChange={check}
            />
          )}
        </div>
      )}
    </details>
  );
}
