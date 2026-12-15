import { ShieldCheck } from 'lucide-react'

/**
 * The Sentinel shield. Day shift: a navy-black shield with a brass-gold edge and check, so it
 * holds up on light paper. Night watch keeps its original amber-on-slate tile.
 */
export default function SentinelBadge() {
  return (
    <span className="flex size-8 shrink-0 items-center justify-center" aria-hidden="true">
      <svg viewBox="0 0 24 24" className="hidden size-8 drop-shadow-[0_1px_1px_rgb(15_26_46/0.35)] day:block">
        <path
          d="M12 1.75 20.25 5v6.4c0 5.2-3.45 9.1-8.25 10.85C7.2 20.5 3.75 16.6 3.75 11.4V5Z"
          fill="var(--badge-ink)"
          stroke="var(--badge-gold)"
          strokeWidth="1.5"
          strokeLinejoin="round"
        />
        <path
          d="M12 4.1 18 6.5v4.9c0 3.9-2.5 6.9-6 8.3-3.5-1.4-6-4.4-6-8.3V6.5Z"
          fill="none"
          stroke="var(--badge-gold)"
          strokeOpacity="0.35"
          strokeWidth="0.75"
        />
        <path
          d="m8.6 11.9 2.4 2.4 4.4-4.6"
          fill="none"
          stroke="var(--badge-gold)"
          strokeWidth="2"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
      </svg>
      <span className="flex size-8 items-center justify-center rounded-md bg-accent text-shift-accent day:hidden">
        <ShieldCheck className="size-4.5" />
      </span>
    </span>
  )
}
