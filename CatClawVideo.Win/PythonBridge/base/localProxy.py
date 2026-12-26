try:
    from com.github.catvod import Proxy as CatVodProxy
except Exception:
    import catclaw_proxy_bridge as CatVodProxy


class Proxy:
    def getUrl(self, local=True):
        return CatVodProxy.get_url(local)

    def getPort(self):
        return CatVodProxy.get_port()
