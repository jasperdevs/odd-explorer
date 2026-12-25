import { useEffect, useState } from "react";

/** What happens one after the other: letters are typed into something, time goes by, or something else is shown. "still" is the moment to stand still at. */
export type Step<T> = { type: string; into: keyof T; also?: Partial<T> } | { wait: number } | { set: Partial<T> } | { change: (now: T) => Partial<T> } | { still: true };
export type Film<T> = { frames: { at: number; view: T }[]; length: number; still: T };

export function film<T extends object>(from: T, steps: Step<T>[]): Film<T> {
  let view = from, at = 0, still = from;
  const frames = [{ at, view }];
  const show = (part: Partial<T>) => {
    view = { ...view, ...part };
    if (frames[frames.length - 1].at === at) frames.pop();
    frames.push({ at, view });
  };
  for (const step of steps) {
    if ("wait" in step) at += step.wait;
    else if ("still" in step) still = view;
    else if ("set" in step) show(step.set);
    else if ("change" in step) show(step.change(view));
    else for (const letter of step.type) {
      show({ ...step.also, [step.into]: `${view[step.into] ?? ""}${letter}` } as Partial<T>);
      at += letter === " " ? 190 : 95 + ((letter.charCodeAt(0) * 37) % 70);
    }
  }
  return { frames, length: at, still };
}

/** Something that grows from one number to another. */
export const grow = <T extends object>(name: keyof T, from: number, to: number, count: number, wait: number): Step<T>[] =>
  Array.from({ length: count }, (_, i) => [{ set: { [name]: from + ((to - from) * (i + 1)) / count } as Partial<T> }, { wait }]).flat();

/** Plays a film over and over while it is on. Before it first plays, it stands still at a good moment. */
export function useFilm<T>({ frames, length, still }: Film<T>, on: boolean) {
  const [now, setNow] = useState(-1);
  useEffect(() => {
    if (!on) return;
    const next = now + 1 < frames.length ? now + 1 : 0;
    const wait = now < 0 ? 0 : (next ? frames[next].at : length) - frames[now].at;
    const timer = setTimeout(() => setNow(next), wait);
    return () => clearTimeout(timer);
  }, [frames, length, now, on]);
  return now < 0 ? still : frames[now].view;
}
