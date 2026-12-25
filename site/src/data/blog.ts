import posts from "virtual:posts";

export type About = { slug: string; title: string; description: string; date: string; updated: string; group: string; picture: string; minutes: number };
export type Text = { html: string };

export { posts };
const texts = import.meta.glob<{ default: Text }>("../blog/*.md");
export const textOf = async (slug: string) => (await texts[`../blog/${slug}.md`]()).default;

export const dateText = (date: string) => new Date(`${date}T12:00:00Z`).toLocaleDateString("en-US", { year: "numeric", month: "long", day: "numeric", timeZone: "UTC" });
export const pictureOf = (post: About) => `${import.meta.env.BASE_URL}assets/site/${post.picture}.webp`;

/** The ones to read next: the ones after it, and always the same ones for a post. */
export function nextTo(post: About) {
  const at = posts.indexOf(post);
  return [1, 2, 3].map((n) => posts[(at + n) % posts.length]).filter((item, i, all) => item !== post && all.indexOf(item) === i);
}
