# walter-cms-2

Walter Studio is a dark-mode CMS built with C# and ASP.NET Core. It uses a local JSON file for its database.

## Run locally

Install the .NET 10 SDK, open a terminal in this directory, and run:

```sh
dotnet run --urls http://localhost:5050
```

Open [Walter Studio](http://localhost:5050/studio). On first run, copy the setup key from the server log and use it to create the first administrator. Choose a password of at least 12 characters. You can also supply your own setup key with the `Cms__SetupKey` environment variable.

## Manage content

- **Pages** have a title, URL slug, template, WYSIWYG body, and draft or published status. Save before opening the draft preview. Published pages are available at `/p/<slug>`.
- **Templates** pair a layout (article, wide, or centered) with a palette. Changes apply to pages that use that template.
- **Colors** define background, surface, text, and accent colors.
- **Users** can be administrators or editors. Administrators manage all four sections. Editors can manage and publish pages. The final administrator cannot be removed or demoted.

## Data and deployment

The app writes records to `App_Data/cms.json` and stores its cookie encryption keys in `App_Data/keys`. Set `Cms__DataDirectory` to an absolute path for a different data directory. Use one running application instance per data directory. Restrict access to the data directory and back it up with its encryption keys. Use HTTPS for a remotely accessible deployment.
