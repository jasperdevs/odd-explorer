import { useEffect, useRef, useState } from "react";

/** The title of a section. Once, when it is well in view, it is the label of a folder that opens and lets three sheets out. */
export default function Title({ children }: { children: string }) {
  const ref = useRef<HTMLHeadingElement>(null);
  const [seen, setSeen] = useState(false);
  useEffect(() => {
    const watcher = new IntersectionObserver(([entry]) => {
      if (!entry.isIntersecting) return;
      watcher.disconnect();
      setSeen(true);
    }, { rootMargin: "0px 0px -22% 0px", threshold: 1 });
    // Not before the letters are there, because the folder is as wide as they are.
    let gone = false;
    document.fonts.load("1em Oddface").catch(() => undefined).then(() => { if (!gone) watcher.observe(ref.current!); });
    return () => { gone = true; watcher.disconnect(); };
  }, []);
  return <h2 ref={ref} className={seen ? "title seen" : "title"}>{children}<i /><i /><i /></h2>;
}
