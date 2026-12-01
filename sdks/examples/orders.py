from placecontext import App, CancellationToken

app = App("orders-python")


@app.workflow("order", name="SDK order approval (Python)")
class Orders:
    @staticmethod
    @app.step("prepare", next_step="review")
    @app.job()
    def prepare(customer: str = "Ada", quantity: int = 2):
        return {"customer": customer, "quantity": quantity}

    @staticmethod
    @app.step("approval", next_step="complete")
    @app.human(instructions="Approve this order?", response_field="approved", response_type="yesNo")
    def approval():
        pass

    @staticmethod
    @app.step("review", next_step="approval")
    @app.agent(instructions="Review this order and explain any concerns.", response_field="review", provider="external")
    def review():
        pass

    @staticmethod
    @app.step("complete", when="eq:approved:true", next_step="$end", else_step="decline")
    @app.job()
    def complete(customer: str = "Ada", approved: bool = False):
        return {"customer": customer, "approved": approved, "status": "complete"}


    @staticmethod
    @app.step("decline", next_step="$end")
    @app.job()
    def decline(customer: str = "Ada"):
        return {"customer": customer, "approved": False, "status": "declined"}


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
