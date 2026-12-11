export default {
    async fetch(request, env) {
        let url = new URL(request.url);
        
        // Các file manifest nằm trong release "setup" (không commit vào repo)
        if (url.pathname === '/launcher.json' || url.pathname === '/latest-versions.json') {
            return fetch(`https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup${url.pathname}`);
        }

        // Chỉ proxy khi path kết thúc bằng .zip, .exe hoặc .dll (version.dll được tải theo hash)
        if (url.pathname.endsWith('.zip') || url.pathname.endsWith('.exe') || url.pathname.endsWith('.dll')) {
            let targetUrl = new URL(`https://github.com/bibicadotnet/ZaloPC-Portable/releases/download${url.pathname}${url.search}`);
            
            let newRequest = new Request(targetUrl, {
                method: request.method,
                headers: request.headers,
                body: request.body
            });
            
            return fetch(newRequest);
        }
        
        // Tất cả path khác serve từ Cloudflare Pages
        return env.ASSETS.fetch(request);
    }
};
