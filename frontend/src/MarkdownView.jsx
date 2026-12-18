import ReactMarkdown from "react-markdown";
import remarkGfm from "remark-gfm";
import rehypeHighlight from "rehype-highlight";
import "highlight.js/styles/github-dark.min.css";

export default function MarkdownView({ children }) {
  if (!children) {
    return null;
  }

  return (
    <div className="md">
      <ReactMarkdown
        remarkPlugins={[remarkGfm]}
        rehypePlugins={[[rehypeHighlight, { aliases: { csharp: ["cs", "c#"] } }]]}
      >
        {children}
      </ReactMarkdown>
    </div>
  );
}
