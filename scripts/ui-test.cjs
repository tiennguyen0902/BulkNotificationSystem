// End-to-end UI test in a real (headless) browser, used by CI.
//
// Clicks through the web app the way a person would:
//   admin signs in -> creates and starts a campaign -> an employee signs
//   in, opens the notification and confirms it -> the admin sees who
//   received, read and confirmed.
//
// Needs the stack from docker-compose.yml running and the "playwright"
// package:
//   WEB_URL=http://localhost:5080 SEED_ADMIN_PASSWORD=... \
//   SEED_EMPLOYEE_PASSWORD=... node scripts/ui-test.cjs
//
// Screenshots are written to ./ui-test-artifacts.

const fs = require('fs');
const path = require('path');
const { chromium } = require('playwright');

const WEB = (process.env.WEB_URL ||
    `http://localhost:${process.env.WEB_PORT || 5080}`).replace(/\/$/, '');
const ADMIN_EMAIL = 'admin@company.example';
const ADMIN_PASSWORD = process.env.SEED_ADMIN_PASSWORD;
const EMPLOYEE_PASSWORD = process.env.SEED_EMPLOYEE_PASSWORD;
const OUT = process.env.UI_TEST_OUT || 'ui-test-artifacts';
const TIME_ZONE = 'Asia/Ho_Chi_Minh';

if (!ADMIN_PASSWORD || !EMPLOYEE_PASSWORD) {
    console.error('SEED_ADMIN_PASSWORD and SEED_EMPLOYEE_PASSWORD are required.');
    process.exit(2);
}

fs.mkdirSync(OUT, { recursive: true });

let page;
let currentStep = 'start';
const browserErrors = [];

function note(message) {
    console.log(`::notice title=ui-test::${message}`);
}

async function step(name, action) {
    currentStep = name;
    await action();
    // Blazor shows this bar when the server side hit an unhandled error.
    if (await page.locator('#blazor-error-ui').isVisible()) {
        throw new Error('The page shows the "unexpected error" bar.');
    }
    console.log(`[ok] ${name}`);
}

async function shot(name) {
    await page.screenshot({ path: path.join(OUT, name), fullPage: true });
}

// Blazor's @bind updates on the "change" event; fill() only fires "input".
async function type(selector, value) {
    const field = page.locator(selector);
    await field.fill(value);
    await field.dispatchEvent('change');
}

async function signIn(email, password) {
    await page.goto(`${WEB}/login`);
    await type('#login-email', email);
    await type('#login-password', password);
    await page.locator('#login-submit').click();
}

async function signOut() {
    await page.locator('#logout').click();
    await page.waitForURL(`${WEB}/login`);
    await page.locator('#login-email').waitFor();
}

function exactText(selector, text) {
    const escaped = String(text).replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
    return page.locator(selector, { hasText: new RegExp(`^\\s*${escaped}\\s*$`) });
}

async function main() {
    const browser = await chromium.launch();
    const context = await browser.newContext({
        viewport: { width: 1280, height: 900 },
        locale: 'vi-VN',
        timezoneId: TIME_ZONE,
    });
    context.setDefaultTimeout(30_000);
    page = await context.newPage();
    page.on('pageerror', (e) => browserErrors.push(`pageerror: ${e.message}`));
    page.on('console', (m) => {
        if (m.type() === 'error') browserErrors.push(`console: ${m.text()}`);
    });

    const title = `Kiểm thử giao diện ${Date.now()}`;
    const content = 'Nội dung thông báo dùng để kiểm thử.\nDòng thứ hai.';
    let campaignUrl = '';
    let employeeCode = '';

    await step('visitor is sent to the login page', async () => {
        await page.goto(`${WEB}/`);
        await page.waitForURL(`${WEB}/login`);
        await page.locator('#login-email').waitFor();
        await shot('01-login.png');
    });

    await step('wrong password shows an error', async () => {
        await signIn(ADMIN_EMAIL, 'definitely-wrong-password');
        await page.locator('#login-error', { hasText: 'Sai email' }).waitFor();
    });

    await step('admin signs in and lands on the campaign list', async () => {
        await signIn(ADMIN_EMAIL, ADMIN_PASSWORD);
        await page.waitForURL(`${WEB}/`);
        await page.locator('h1', { hasText: 'Chiến dịch thông báo' }).waitFor();
        await page.locator('#current-user', { hasText: 'System Administrator' }).waitFor();
    });

    await step('session survives a page reload (F5)', async () => {
        await page.reload();
        await page.locator('h1', { hasText: 'Chiến dịch thông báo' }).waitFor();
        await page.locator('#current-user', { hasText: 'System Administrator' }).waitFor();
    });

    await step('admin creates a campaign for all employees', async () => {
        await type('#campaign-title', title);
        await type('#campaign-content', content);
        await page.locator('#campaign-create').click();
        await page.waitForURL(/\/campaigns\/[0-9a-f-]{36}$/);
        campaignUrl = page.url();
        await page.locator('#campaign-status', { hasText: 'Nháp' }).waitFor();
        await page.locator('h1', { hasText: title }).waitFor();
        await exactText('#stat-total', 100).waitFor();
        await shot('02-admin-campaign-draft.png');
    });

    await step('admin starts the campaign and watches it finish', async () => {
        await page.locator('#campaign-start').click();
        await page.locator('#campaign-status', { hasText: 'Hoàn tất' })
            .waitFor({ timeout: 180_000 });
        await exactText('#stat-pending', 0).waitFor();
        await exactText('#stat-processing', 0).waitFor();
        await exactText('#stat-read', 0).waitFor();

        // Pick a recipient whose notification was really sent.
        for (const code of ['NV001', 'NV002', 'NV003', 'NV004', 'NV005']) {
            const sent = page.locator(`tr[data-employee="${code}"] .badge`, { hasText: 'Đã gửi' });
            if (await sent.count() > 0) { employeeCode = code; break; }
        }
        if (!employeeCode) throw new Error('None of NV001..NV005 received the notification.');
        await shot('03-admin-campaign-sent.png');
    });

    const employeeEmail = () => `${employeeCode.toLowerCase()}@company.example`;
    const inboxItem = () => page.locator('#inbox-list .inbox-item', { hasText: title });

    await step('employee signs in and sees the new notification', async () => {
        await signOut();
        await signIn(employeeEmail(), EMPLOYEE_PASSWORD);
        await page.waitForURL(`${WEB}/inbox`);
        await inboxItem().waitFor();
        await inboxItem().locator('.badge', { hasText: 'Mới' }).waitFor();
        await page.locator('#unread-count').waitFor();
        await shot('04-employee-inbox.png');
    });

    await step('opening the notification marks it as read', async () => {
        await inboxItem().click();
        await page.locator('#notification-content', { hasText: 'Dòng thứ hai.' }).waitFor();
        await inboxItem().locator('.badge', { hasText: 'Đã đọc' }).waitFor();
        await page.locator('#read-at').waitFor();
    });

    await step('employee confirms the notification', async () => {
        await page.locator('#ack-button').click();
        await page.locator('#ack-done').waitFor();
        await inboxItem().locator('.badge', { hasText: 'Đã xác nhận' }).waitFor();
        await shot('05-employee-acknowledged.png');
    });

    await step('employee cannot open the admin pages', async () => {
        await page.goto(`${WEB}/`);
        await page.waitForURL(`${WEB}/inbox`);
        await page.goto(campaignUrl);
        await page.waitForURL(`${WEB}/inbox`);
        await inboxItem().waitFor();
    });

    await step('admin sees who received, read and confirmed', async () => {
        await signOut();
        await signIn(ADMIN_EMAIL, ADMIN_PASSWORD);
        await page.waitForURL(`${WEB}/`);
        await page.locator('#campaign-list a[href^="campaigns/"]').first().waitFor();
        await page.goto(campaignUrl);
        await exactText('#stat-read', 1).waitFor();
        await exactText('#stat-acknowledged', 1).waitFor();
        await exactText('#stat-delivered', 1).waitFor();

        const row = page.locator(`tr[data-employee="${employeeCode}"]`);
        const readAt = (await row.locator('td[data-col="read"]').innerText()).trim();
        const ackAt = (await row.locator('td[data-col="acknowledged"]').innerText()).trim();
        if (!/^\d{2}\/\d{2}\/\d{4} \d{2}:\d{2}$/.test(readAt) || !ackAt) {
            throw new Error(`Row ${employeeCode} has no read/confirm time (read "${readAt}", confirmed "${ackAt}").`);
        }

        // Times must be shown in the browser's time zone, not the server's.
        const now = new Date();
        const localHour = (d) => new Intl.DateTimeFormat('en-GB', {
            timeZone: TIME_ZONE, hour: '2-digit', hourCycle: 'h23',
        }).format(d);
        const allowed = [localHour(now), localHour(new Date(now.getTime() - 15 * 60_000))];
        if (!allowed.includes(readAt.slice(11, 13))) {
            throw new Error(`Read time "${readAt}" is not in ${TIME_ZONE} (expected hour ${allowed[0]}).`);
        }
        await shot('06-admin-read-tracking.png');
        note(`Admin page shows ${employeeCode} read at ${readAt} (${TIME_ZONE}) and confirmed at ${ackAt}`);
    });

    await browser.close();

    if (browserErrors.length > 0) {
        console.log('Browser console errors (not fatal):');
        for (const e of browserErrors.slice(0, 20)) console.log(`  ${e}`);
    }
    note(`UI test passed: 11 steps, ${browserErrors.length} browser console errors`);
}

main().catch(async (error) => {
    let bodyText = '';
    try {
        await page.screenshot({ path: path.join(OUT, 'failure.png'), fullPage: true });
        bodyText = (await page.locator('body').innerText()).slice(0, 1200);
    } catch { /* browser already gone */ }

    const details = [
        `Step "${currentStep}" failed: ${error.message}`,
        `URL: ${page ? page.url() : '(no page)'}`,
        '--- page text ---',
        bodyText,
        '--- browser errors ---',
        ...browserErrors.slice(0, 10),
    ].join('\n');

    console.error(details);
    console.log(`::error title=ui-test::${details.replace(/%/g, '%25').replace(/\r/g, '').replace(/\n/g, '%0A')}`);
    process.exit(1);
});
