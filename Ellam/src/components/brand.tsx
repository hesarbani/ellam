export function Brand({ compact = false }: { compact?: boolean }) {
  return <div className="brand-lockup flex items-center gap-3"><svg viewBox="0 0 44 44" width="42" height="42" fill="none" aria-hidden="true"><rect width="44" height="44" rx="14" fill="#5B5CEB"/><path d="M11 27.5 19.1 13h6.1l7.9 14.5-3.1 5.1-7.8-13.3-7.7 13.3-3.5-5.1Z" fill="white"/><path d="M16.4 29.7h11.3l-2.2-3.8h-6.9l-2.2 3.8Z" fill="#B9F2DF"/></svg>{!compact && <span><strong className="persian-brand">اعلام<span className="brand-dot">.</span></strong><small>دستیار هوشمند فروش</small></span>}</div>;
}
