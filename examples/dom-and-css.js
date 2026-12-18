// Plain DOM/CSS example: works in any app.

grapple.css(`
  ::selection { background: #7c5cff; color: white; }
`);

// React/Vue app shells often mount into #app or #root; wait for either.
grapple.when("#app, #root", (root) => {
  grapple.log("app container mounted:", root.id);
});

// Fire once per SPA navigation.
grapple.onNavigate(({ to }) => {
  document.title = "grapple - " + new URL(to).pathname;
});
