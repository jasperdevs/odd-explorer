import { language, t, type Key } from "../i18n";
import { changed, type File } from "./files";

export function sizeText(size: number) {
  if (size < 1024) return t("a.bytes", { n: size });
  let unit = -1;
  for (; size >= 1024; unit++) size /= 1024;
  return `${size.toLocaleString(language, { maximumFractionDigits: size < 10 ? 1 : 0 })} ${["KB", "MB", "GB"][unit]}`;
}

/** The time today, then "Yesterday", then the day, and the year when it is another one. */
export function dateText(file: File) {
  const date = changed(file), days = Math.round((new Date().setHours(0, 0, 0, 0) - new Date(date).setHours(0, 0, 0, 0)) / 86_400_000);
  if (days <= 0) return date.toLocaleTimeString(language, { hour: "numeric", minute: "2-digit" });
  if (days === 1) return t("a.yesterday");
  const year = date.getFullYear() === new Date().getFullYear() ? undefined : "numeric";
  // The app says 23 Dec in English.
  if (language === "en") return [date.getDate(), date.toLocaleDateString("en", { month: "short" }), year && date.getFullYear()].filter(Boolean).join(" ");
  return date.toLocaleDateString(language, { day: "numeric", month: "short", year });
}

export const wholeDate = (file: File) => changed(file).toLocaleString(language, { day: "numeric", month: "numeric", year: "numeric", hour: "numeric", minute: "2-digit" }).replace(",", "");
const endOf = ({ name, kind }: File) => (kind !== "folder" && /\.([^.]+)$/.exec(name)?.[1].toUpperCase()) || "";
export const kindText = (file: File) => [endOf(file), t(`a.kind.${file.kind}` as Key)].filter(Boolean).join(" · ");
