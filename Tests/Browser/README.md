# Product editor browser tests

Run `npm install` and `npx playwright install chromium` from this directory. Set `MERDAS_BROWSER_EXECUTABLE` to use an installed Chromium browser.

The live tests create products in a disposable local MerdasGold database. Start the app on that database with two selectable categories, including one with no required custom fields or size. Set these environment variables before running `npm test`.

- `MERDAS_BROWSER_TEST_URL` is the local app origin.
- `MERDAS_BROWSER_TEST_USER` defaults to `admin`.
- `MERDAS_BROWSER_TEST_PASSWORD` is the local test administrator's password.
- `MERDAS_BROWSER_TEST_CATEGORY` is the ID of the selectable category with no required custom fields or size.

For browser checks with stubbed responses, set `MERDAS_EDITOR_PREVIEW` to a rendered RTL HTML preview containing the new-product form and the image-upload step, with its styles included. The test preview needs selectable categories with values `1` and `2`. The tests load the project's actual product editor script.
