import type { ReactNode } from "react";
import { useFilm, type Film } from "./film";

/** Draws what a film shows now. */
export const Play = <T,>({ film, playing, draw }: { film: Film<T>; playing: boolean; draw: (now: T) => ReactNode }) => draw(useFilm(film, playing));
