# Workshop development

The browser, desktop, and mobile versions of Workshop use this API. Keep shared behavior, authorization, validation, and persistence here. Check affected routes and migrations when changing a response or request used by Workshop.

The shared UI and the desktop and mobile apps live in the sibling `client/` checkout of `rZulan/DevHubClient`. Account for those callers when you change an API contract, and record the matching client and API revisions for changes that span both repositories. The client README documents the development setup for another computer.
