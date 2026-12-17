"use client";
import { useParams } from "next/navigation";
import { useEffect, useRef, useState } from "react";
import { CheckCircle, MessageCircle, Send } from "lucide-react";
import { API_URL } from "@/lib/api";
import styles from "./visitor.module.css";

type Conversation = {
  name: string; type: "LiveChat" | "WebForm";
  items: { id: string; direction: string; content: string; createdAt: string }[];
};

export default function ConnectPage() {
  const { id } = useParams<{ id: string }>();
  return <Visitor key={id} id={id}/>;
}

function Visitor({ id }: { id: string }) {
  const [chat,setChat] = useState<Conversation>();
  const [name,setName] = useState("");
  const [content,setContent] = useState("");
  const [error,setError] = useState("");
  const [done,setDone] = useState(false);
  const [busy,setBusy] = useState(false);
  const visitor = useRef("");
  const requestId = useRef("");
  const history = useRef<HTMLDivElement>(null);
  const url = API_URL + "/api/v1/communications/public/" + encodeURIComponent(id);

  useEffect(() => {
    const controller = new AbortController();
    const key = "ellam-visitor-" + id;
    let timer: ReturnType<typeof setTimeout>;
    async function read() {
      try {
        if (!visitor.current) {
          visitor.current = sessionStorage.getItem(key) || Array.from(crypto.getRandomValues(new Uint8Array(32)), n => n.toString(16).padStart(2,"0")).join("");
          sessionStorage.setItem(key,visitor.current);
        }
        const response = await fetch(url,{signal:controller.signal,cache:"no-store",credentials:"omit",headers:{"X-Ellam-Visitor":visitor.current}});
        if (!response.ok) throw new Error();
        const result: Conversation = await response.json();
        if (controller.signal.aborted) return;
        setChat(result);
        setError(previous => previous === "ارتباط با کانال برقرار نشد." ? "" : previous);
        if (result.type === "LiveChat") timer = setTimeout(read,3000);
      } catch {
        if (!controller.signal.aborted) {
          setError("ارتباط با کانال برقرار نشد.");
          timer = setTimeout(read,10000);
        }
      }
    }
    void read();
    return () => { controller.abort(); clearTimeout(timer); };
  },[url,id]);

  const last = chat?.items.at(-1)?.id;
  useEffect(() => {
    if (history.current) history.current.scrollTop = history.current.scrollHeight;
  },[last]);

  async function send(event: React.FormEvent) {
    event.preventDefault();
    if (!name.trim() || !content.trim() || busy) return;
    setBusy(true);
    setError("");
    try {
      requestId.current ||= crypto.randomUUID();
      const response = await fetch(url,{method:"POST", credentials:"omit",
        headers:{"Content-Type":"application/json","X-Ellam-Visitor":visitor.current},
        body: JSON.stringify({name,content,clientRequestId:requestId.current})});
      if (!response.ok) throw new Error();
      setDone(true);
      setContent("");
      requestId.current = "";
    } catch { setError("پیام ثبت نشد. لطفاً دوباره تلاش کنید."); }
    finally { setBusy(false); }
  }

  const live = chat?.type === "LiveChat";
  return <main className={styles.page}><section>
    <header><MessageCircle/><h1>{chat?.name ?? "ارتباط با ما"}</h1></header>
    {error && <p role="alert">{error}</p>}
    {!chat && !error && <p>در حال اتصال…</p>}
    {live && <div ref={history} className={styles.log} role="log" aria-label="گفتگو">
      {!last && <p>سلام! چطور می‌توانیم کمکتان کنیم؟</p>}
      {chat.items.map(m => <article key={m.id} data-direction={m.direction}>
        <small>{m.direction === "Inbound" ? "شما" : "کارشناس"} · {new Date(m.createdAt).toLocaleTimeString("fa-IR",{hour:"2-digit",minute:"2-digit"})}</small>
        <div dir="auto">{m.content}</div>
      </article>)}
    </div>}
    {done && !live ? <p role="status"><CheckCircle/> درخواست شما ثبت شد.</p> : chat &&
      <form onSubmit={send}>
        <label>نام شما<input required maxLength={120} value={name} disabled={busy} onChange={e=>{setName(e.target.value);requestId.current="";}}/></label>
        <label>{live?"پیام":"درخواست و راه تماس برای پیگیری"}<textarea required rows={live?2:5} maxLength={4000} value={content}
          disabled={busy} onChange={e=>{setContent(e.target.value);requestId.current="";setDone(false);}}/></label>
        <button disabled={busy || !name.trim() || !content.trim()}><Send size={17}/>{busy?"در حال ثبت…":live?"ارسال پیام":"ثبت درخواست"}</button>
        {done && <small role="status">پیام ثبت شد.</small>}
      </form>}
  </section></main>;
}
