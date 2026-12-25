import { useEffect, useRef, useState } from "react";

/** Whether something can be seen now, so that it only moves then. */
export function useSeen<T extends Element>(threshold = 0.2) {
  const ref = useRef<T>(null);
  const [seen, setSeen] = useState(false);
  useEffect(() => {
    const watcher = new IntersectionObserver(([entry]) => setSeen(entry.isIntersecting), { threshold });
    watcher.observe(ref.current!);
    return () => watcher.disconnect();
  }, [threshold]);
  return { ref, seen };
}
