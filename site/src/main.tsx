import { lazy, StrictMode, Suspense } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter, Routes, Route } from "react-router";
import "@fontsource-variable/onest/index.css";
import "./index.css";
import "./demo/demo.css";
import Layout from "./components/Layout";
import ScrollToTop from "./components/ScrollToTop";
import Home from "./pages/Home";
import Downloads from "./pages/Downloads";
import Compare from "./pages/Compare";
import Donate from "./pages/Donate";
import Privacy from "./pages/Privacy";
import NotFound from "./pages/NotFound";
import { loadLanguage, start } from "./i18n";

// The blog is not needed for the rest of the site.
const Blog = lazy(() => import("./pages/Blog"));
const Post = lazy(() => import("./pages/Post"));

const root = createRoot(document.getElementById("root")!);

loadLanguage().finally(() => root.render(
  <StrictMode>
    <BrowserRouter basename={start}>
      <ScrollToTop />
      <Routes>
        <Route element={<Layout />}>
          <Route path="/" element={<Home />} />
          <Route path="/downloads" element={<Downloads />} />
          <Route path="/compare" element={<Compare />} />
          <Route path="/donate" element={<Donate />} />
          <Route path="/privacy" element={<Privacy />} />
          <Route path="/blog" element={<Suspense><Blog /></Suspense>} />
          <Route path="/blog/:slug" element={<Suspense><Post /></Suspense>} />
          <Route path="*" element={<NotFound />} />
        </Route>
      </Routes>
    </BrowserRouter>
  </StrictMode>
));
