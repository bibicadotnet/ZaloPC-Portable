export default {
    async fetch(request, env) {
        let url = new URL(request.url);
        
        // launcher.json nằm trong release "setup" (không commit vào repo)
        if (url.pathname === '/launcher.json') {
            return fetch('https://github.com/bibicadotnet/ZaloPC-Portable/releases/download/setup/launcher.json');
        }

        // Chỉ proxy khi path kết thúc bằng .zip hoặc .exe
        if (url.pathname.endsWith('.zip') || url.pathname.endsWith('.exe')) {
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
