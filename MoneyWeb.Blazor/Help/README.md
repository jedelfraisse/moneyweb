# Help articles

Every `.md` file in this folder (except this README) is an article in the website's Help section, at
`/help/{file-name}`. Articles are built into the app when it compiles, so a new or changed article goes live with the
next deploy.

## Writing one

1. Add `your-topic.md` here. The file name becomes the address, so use lowercase words with dashes.
2. Start it with this header:

   ```
   ---
   title: Your topic
   summary: One sentence for the list on the Help page.
   order: 20
   ---
   ```

   Lower `order` numbers are listed first.
3. Write the article in plain Markdown below the header. Don't repeat the title as a `#` heading; the page shows it. Start sections at `##`.

## What's new

`whats-new.md` is the feature summary and change log that the early-development bar links to. When a feature ships,
add a line under the current month in plain words for users (no internal details), and update the summary if needed.

## Notes

- Raw HTML isn't allowed (it's shown as text), so stick to Markdown: headings, lists, bold, links, tables and code.
- Link to another article with `/help/other-file-name`, and to app pages with their address, such as `/bank-accounts`.
- Help pages are public: anyone can read them without signing in. Keep personal details and real account numbers out of them.

## Linking from the site

Pages use `PageInfoPopover` for small help markers next to headings and fields:

- `Kind="Info"` (default): **(i)**, what this is.
- `Kind="Important"`: **(!)**, something not to miss.
- `Kind="Question"`: **(?)**, the answer to a common question.

Give it `HelpSlug="your-topic"` to add a "More help" link to the article. Add `#section-name` to jump to a section:
section anchors are the `##` heading in lowercase with dashes, so `## The first month or two` becomes
`#the-first-month-or-two`.
