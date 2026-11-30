from placecontext import App, CancellationToken

app = App("orders-python")


@app.workflow("order", name="SDK order approval (Python)")
class Orders:
    @staticmethod
    @app.step(1)
    @app.job()
    def prepare(customer: str = "Ada", quantity: int = 2):
        return {"customer": customer, "quantity": quantity}

    @staticmethod
    @app.step(3)
    @app.human(instructions="Approve this order?", response_field="approved", response_type="yesNo")
    def approval():
        pass

    @staticmethod
    @app.step(2)
    @app.agent(instructions="Review this order and explain any concerns.", response_field="review", provider="external")
    def review():
        pass

    @staticmethod
    @app.step(4, when="eq:approved:true")
    @app.job()
    def complete(customer: str = "Ada", approved: bool = False):
        return {"customer": customer, "approved": approved, "status": "complete"}


@app.workflow("cancellation", name="SDK cancellation (Python)")
class CancellationExample:
    @staticmethod
    @app.step(1)
    @app.job("wait")
    def wait(cancellation: CancellationToken, seconds: int = 60):
        cancellation.wait(seconds)
        return {"finished": True}


if __name__ == "__main__":
    app.run()
