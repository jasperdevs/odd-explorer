import { Link } from "react-router";
import { dateText, posts, pictureOf, type About } from "../data/blog";

export function PostCard({ post, first }: { post: About; first?: boolean }) {
  return (
    <article className={`post-card ${first ? "first" : ""}`}>
      <img src={pictureOf(post)} alt="" width={1200} height={800} loading={first ? "eager" : "lazy"} decoding="async" />
      <div>
        <p className="kind">{post.group}</p>
        <h2><Link to={`/blog/${post.slug}/`}>{post.title}</Link></h2>
        <p>{post.description}</p>
        <p className="when">{dateText(post.updated)} · {post.minutes} min read</p>
      </div>
    </article>
  );
}

/** The blog is only in English, and so is everything around it here. */
export default function Blog() {
  return (
    <div className="wrap blog" lang="en" dir="ltr">
      <header className="blog-header">
        <h1>Blog</h1>
        <p>Guides about files: finding them, naming them, and copying them safely.</p>
      </header>
      <div className="posts">
        {posts.map((post, i) => <PostCard key={post.slug} post={post} first={i === 0} />)}
      </div>
    </div>
  );
}
