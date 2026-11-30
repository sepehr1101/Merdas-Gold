const assert = require("node:assert/strict");
const { randomUUID } = require("node:crypto");
const { readFile } = require("node:fs/promises");
const http = require("node:http");
const path = require("node:path");
const { test } = require("node:test");
const { chromium } = require(process.env.MERDAS_PLAYWRIGHT_MODULE || "playwright");

const appUrl = process.env.MERDAS_BROWSER_TEST_URL;
const preview = process.env.MERDAS_EDITOR_PREVIEW;
const png = Buffer.from(
    "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGNocBAAAAIUANHt4MJiAAAAAElFTkSuQmCC",
    "base64"
);
const editUrl = step => new RegExp(`/admin/catalog/products/edit/\\d+\\?step=${step}(?:&|$)`);
const form = page => page.locator("#product-editor-form");
const upload = page => page.locator(".image-upload");
const field = (scope, name) => scope.locator(`[name="${name}"]`);
const draftButton = page => form(page).locator("article:not([hidden]) button[type=submit]");

async function browserPage(t, viewport) {
    const browser = await chromium.launch({
        executablePath: process.env.MERDAS_BROWSER_EXECUTABLE || undefined
    });
    t.after(() => browser.close());
    const page = await browser.newPage({ viewport });
    page.setDefaultTimeout(10_000);
    return page;
}

async function checkUploadControls(page) {
    const button = upload(page).locator("button[type=submit]");
    await button.waitFor({ state: "visible" });
    const styles = await button.evaluate(element => ({
        height: element.getBoundingClientRect().height,
        standardHeight: parseFloat(getComputedStyle(element).getPropertyValue("--control-height-admin")),
        font: parseFloat(getComputedStyle(element).fontSize),
        standardFont: parseFloat(getComputedStyle(element).getPropertyValue("--text-label"))
    }));
    assert.ok(styles.height >= styles.standardHeight);
    assert.equal(styles.font, styles.standardFont);
    assert.ok(await upload(page).evaluate(element => element.scrollWidth <= element.clientWidth + 1));
}

async function selectImage(page) {
    const image = field(upload(page), "Image");
    await image.setInputFiles({ name: "test-product.png", mimeType: "image/png", buffer: png });
    assert.equal(await image.evaluate(element => element.files[0].name), "test-product.png");
    assert.equal(await image.evaluate(async element => {
        const bitmap = await createImageBitmap(element.files[0]);
        const width = bitmap.width;
        bitmap.close();
        return width;
    }), 1);
}

test("rendered upload form matches admin sizing on desktop and mobile", { skip: !preview }, async t => {
    const page = await browserPage(t, { width: 1440, height: 900 });
    const server = await previewServer(t);
    await page.goto(server);
    await checkUploadControls(page);
    await page.setViewportSize({ width: 390, height: 844 });
    await checkUploadControls(page);
    await selectImage(page);
    await page.route("**/account/catalog/images/save", route => route.fulfill({ status: 204 }));
    const request = page.waitForRequest(request => request.url().endsWith("/account/catalog/images/save"));
    await upload(page).locator('button[type="submit"]').click();
    const sent = await request;
    assert.match(sent.headers()["content-type"], /^multipart\/form-data; boundary=/);
    const body = sent.postDataBuffer();
    assert.ok(body.includes(Buffer.from('name="Image"; filename="test-product.png"')));
    assert.ok(body.includes(png));
});

test("duplicate-code response preserves form values and a corrected draft continues to images", { skip: !preview }, async t => {
    const page = await browserPage(t, { width: 1280, height: 800 });
    const server = await previewServer(t);
    let attempts = 0;
    await page.route("**/account/catalog/products/save", async route => {
        attempts++;
        const payload = route.request().postData();
        assert.match(payload, /Test product title/);
        assert.match(payload, /name="PrimaryCategoryId"\r\n\r\n2/);
        if (attempts === 1) {
            assert.match(payload, /DUPLICATE-01/);
            await route.fulfill({ status: 422, json: { message: "Invalid product", errors: { Code: "Duplicate code" } } });
        } else {
            assert.match(payload, /CORRECTED-01/);
            await route.fulfill({ json: { redirect: "/admin/catalog/products/edit/42?step=3&status=saved" } });
        }
    });
    await page.goto(server);
    await field(form(page), "Title").fill("Test product title");
    await field(form(page), "Code").fill("DUPLICATE-01");
    await field(form(page), "PrimaryCategoryId").selectOption("2");
    await draftButton(page).click();
    const code = field(form(page), "Code");
    await page.locator("#product-error-Code").waitFor();
    assert.equal(await code.inputValue(), "DUPLICATE-01");
    assert.equal(await code.getAttribute("aria-invalid"), "true");
    assert.equal(await field(form(page), "Title").inputValue(), "Test product title");
    assert.equal(await field(form(page), "PrimaryCategoryId").inputValue(), "2");
    await code.fill("CORRECTED-01");
    await draftButton(page).click();
    await page.waitForURL(editUrl(3));
    assert.equal(attempts, 2);
});

async function previewServer(t) {
    const html = await readFile(preview, "utf8");
    const script = await readFile(path.join(__dirname, "../../WebApp/wwwroot/scripts/product-editor.js"));
    const server = http.createServer((request, response) => {
        if (request.url === "/product-editor.js") {
            response.writeHead(200, { "Content-Type": "application/javascript" });
            response.end(script);
        } else if (request.url === "/" || request.url.startsWith("/admin/catalog/products/edit/")) {
            response.writeHead(200, { "Content-Type": "text/html; charset=utf-8" });
            response.end(html.replace("</body>", '<script src="/product-editor.js"></script></body>'));
        } else {
            response.writeHead(404).end();
        }
    });
    await new Promise((resolve, reject) => {
        server.once("error", reject);
        server.listen(0, "127.0.0.1", resolve);
    });
    t.after(() => new Promise(resolve => server.close(resolve)));
    return `http://127.0.0.1:${server.address().port}/`;
}

async function openTestApp(t, viewport) {
    const url = new URL(appUrl);
    assert.ok(["localhost", "127.0.0.1", "[::1]"].includes(url.hostname), "Use a local app on a disposable test database");
    const password = process.env.MERDAS_BROWSER_TEST_PASSWORD;
    assert.ok(password, "Set MERDAS_BROWSER_TEST_PASSWORD for the local test administrator");
    const page = await browserPage(t, viewport);
    await page.goto(new URL("/login", url).href);
    const login = page.locator('form[action="/account/login"]');
    await field(login, "UserName").fill(process.env.MERDAS_BROWSER_TEST_USER || "admin");
    await field(login, "Password").fill(password);
    await login.locator('button[type="submit"]').click();
    await page.waitForURL("**/admin");
    return { page, url };
}

async function beginProduct(page, url, title, code, category) {
    await page.goto(new URL(`/admin/catalog/products/new?category=${encodeURIComponent(category)}`, url).href);
    await field(form(page), "Title").fill(title);
    await field(form(page), "Code").fill(code);
}

test("live editor retains inputs across category change and duplicate-code rejection", { skip: !appUrl }, async t => {
    const { page, url } = await openTestApp(t, { width: 1280, height: 800 });
    const code = "EDIT-" + randomUUID();
    const category = process.env.MERDAS_BROWSER_TEST_CATEGORY;
    assert.ok(category, "Set MERDAS_BROWSER_TEST_CATEGORY to a selectable test category ID");
    await beginProduct(page, url, "Duplicate fixture", code, category);
    await draftButton(page).click();
    await page.waitForURL(editUrl(3));

    await beginProduct(page, url, "Preserved title", code, category);
    const select = field(form(page), "PrimaryCategoryId");
    const second = await select.locator("option").evaluateAll((options, initial) =>
        options.find(option => option.value && option.value !== initial)?.value, category);
    assert.ok(second, "Seed a second selectable category in the test database");
    await select.selectOption(second);
    await draftButton(page).click();
    await page.locator("#product-error-Code").waitFor();
    assert.equal(await field(form(page), "Title").inputValue(), "Preserved title");
    assert.equal(await field(form(page), "Code").inputValue(), code);
    assert.equal(await select.inputValue(), second);
    assert.equal(await field(form(page), "Code").getAttribute("aria-invalid"), "true");
    await field(form(page), "Code").fill(code + "-NEW");
    await draftButton(page).click();
    await page.waitForURL(editUrl(3));
});

test("live mobile editor uploads an image and publishes a single-model product", { skip: !appUrl }, async t => {
    const { page, url } = await openTestApp(t, { width: 390, height: 844 });
    const category = process.env.MERDAS_BROWSER_TEST_CATEGORY;
    assert.ok(category, "Use a selectable test category with no required custom fields or size");
    await beginProduct(page, url, "Mobile publication test", "MOBILE-" + randomUUID(), category);
    await draftButton(page).click();
    await page.waitForURL(editUrl(3));
    await checkUploadControls(page);
    await selectImage(page);
    await field(upload(page), "AltText").fill("Uploaded by browser test");
    await upload(page).locator('button[type="submit"]').click();
    await page.waitForURL("**/*status=image-saved");
    const image = page.getByAltText("Uploaded by browser test");
    await image.waitFor();
    assert.ok(await image.evaluate(async element => { await element.decode(); return element.naturalWidth > 0; }));

    await page.locator(".stepper button").nth(3).click();
    const variant = page.locator('form[action="/account/catalog/variants/save"]');
    await field(variant, "ExactGoldWeightGrams").fill("1.250");
    await field(variant, "Quantity").fill("3");
    assert.equal(await field(variant, "Title").count(), 0);
    await variant.locator('button[type="submit"]').click();
    await page.waitForURL("**/*status=variant-saved");
    await page.locator(".stepper button").nth(4).click();
    await page.locator(".publication-requirements").waitFor();
    assert.match(await page.locator(".publication-requirements").innerText(), /اجرت و سود/);

    await page.locator(".stepper button").nth(1).click();
    await field(form(page), "MakingFeePercent").fill("0");
    await field(form(page), "SellerProfitPercent").fill("0");
    await page.locator('.stepper button[value="5"]').click();
    await page.waitForURL(editUrl(5));
    await page.locator('form[action="/account/catalog/products/publish"] button').click();
    await page.waitForURL("**/*status=published");
    assert.match(await page.locator(".status-badge").innerText(), /فعال/);
});
