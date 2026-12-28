"""Structural, dynamic and observable coverage of features (ch. 8.1)."""
from collections import Counter


class Coverage:
    def __init__(self):
        self.structural = Counter()     # feature occurs in a program
        self.dynamic = Counter()        # feature was executed (interpreter)
        self.observable = Counter()     # result of the feature could influence a compared snapshot

    def merge(self, other):
        self.structural.update(other.structural)
        self.dynamic.update(other.dynamic)
        self.observable.update(other.observable)

    def to_json(self):
        return {"structural": dict(self.structural), "dynamic": dict(self.dynamic), "observable": dict(self.observable)}

    @staticmethod
    def from_json(data):
        c = Coverage()
        c.structural.update(data.get("structural", {}))
        c.dynamic.update(data.get("dynamic", {}))
        c.observable.update(data.get("observable", {}))
        return c
